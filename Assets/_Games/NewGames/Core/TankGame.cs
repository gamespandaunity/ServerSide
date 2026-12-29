using System;
using System.Collections.Generic;

namespace GamesPanda.MiniGames
{
    public enum TankItem { None, Coin, Gem, Repair, Shield, Speed, Fire, Rapid, Mystery }

    public enum TankEvent { Fired, WallHit, SteelHit, BrickGone, TankHit, Absorbed, TankDead, Spawned, ItemShown, Picked, ItemGone, Warned, ArenaOver, ArenaStart }

    /// <summary>
    /// A match of Tank Battle 3D (owner's design v1.0, 25 Dec 2026) in plain C#: 25 x 15 cells, 20 ticks a second, whole
    /// numbers only, so that the seed and both players' inputs are the whole match on every phone and on the server.
    /// Seat 0 is blue and starts top left, seat 1 red, bottom right; every battlefield is the same turned half round.
    /// </summary>
    public sealed class TankGame
    {
        public const int W = TankMap.Wide, H = TankMap.High, Cells = W * H, Unit = 1000, TickRate = 20;
        public const int MatchTicks = 600 * TickRate, ArenaTicks = 120 * TickRate, BreakTicks = 60, StartTicks = 20;
        public const byte Floor = 0, Steel = 1, Brick = 2, Cracked = 3;
        public const int FullHp = 100, Damage = 25, Reload = 10, FastReload = 7, RespawnTicks = 60, SafeTicks = 40, BoostTicks = 160, ItemTicks = 300, AssistTicks = 160;
        public const int Pace = 150, FastPace = 180, ShellPace = 500, MostEnemies = 8;
        /// <summary>Directions: 0 none, 1 up, 2 right, 3 down, 4 left.</summary>
        public static readonly int[] Dx = { 0, 0, 1, 0, -1 }, Dy = { 0, -1, 0, 1, 0 };
        public const int Scout = 0, Standard = 1, Heavy = 2, Boss = 3;
        static readonly int[] EnemyHp = { 50, 75, 125, 250 }, EnemyPoints = { 100, 150, 200, 350 }, EnemyPace = { 130, 95, 60, 70 }, EnemyReload = { 54, 50, 40, 64 }, EnemyDamage = { 25, 25, 25, 40 };

        public class Tank
        {
            public int id, cell, to = -1, moved, dir = 1, hp, reload;
            public bool Alive => hp > 0;
            public int X => cell % W * Unit + (to < 0 ? 0 : Dx[dir] * moved);
            public int Y => cell / W * Unit + (to < 0 ? 0 : Dy[dir] * moved);
            /// <summary>The cell it mostly stands on.</summary>
            public int Near => to >= 0 && moved * 2 > Unit ? to : cell;
        }

        public sealed class Player : Tank
        {
            public int score, rivalKills, kills, deaths, bricks, gifts, respawnAt, safeUntil, shieldUntil, speedUntil, fireUntil, rapidUntil;
            public int want;        // this tick's input
            public bool fire;
        }

        public sealed class Enemy : Tank
        {
            public int kind, wakes, aimAt, strikeAt, goal;
            public readonly int[] hurt = new int[2], hurtAt = new int[2];       // by each player, for the assist
            public TankItem drops;
        }

        public sealed class Shell { public int id, x, y, dir, owner, damage; public bool gone; }
        public sealed class Item { public int id, cell, until; public TankItem kind; }
        public struct Happening { public TankEvent what; public int cell, who, value; }

        public readonly int seed;
        public readonly int[] order = new int[20];
        public int tick, stage, arenaEnds, startsAt;
        public bool over;
        public TankMap map;
        public readonly byte[] grid = new byte[Cells];
        public readonly Player[] players = { new Player { id = 0 }, new Player { id = 1 } };
        public readonly List<Enemy> enemies = new List<Enemy>();
        public readonly List<Shell> shells = new List<Shell>();
        public readonly List<Item> items = new List<Item>();
        public readonly List<Happening> events = new List<Happening>();     // of the last tick
        /// <summary>Enemies that have still to come.</summary>
        public int Waiting => (coming.Count - next) * 2;
        public int EnemiesLeft { get { int n = Waiting; foreach (var e in enemies) if (e.Alive) n++; return n; } }
        public int SecondsLeft => Math.Max(0, (MatchTicks - tick + TickRate - 1) / TickRate);
        public int ArenaSecondsLeft => Math.Max(0, (arenaEnds - tick + TickRate - 1) / TickRate);
        /// <summary>Between two battlefields, or just before one starts: nobody moves.</summary>
        public bool Still => tick < startsAt;

        readonly TankItem[] hidden = new TankItem[Cells];
        readonly List<(int kind, TankItem drops)> coming = new List<(int, TankItem)>();
        readonly List<int> pads = new List<int>();
        readonly int[] spawn = { W + 1, Cells - W - 2 };
        Dice dice;
        int next, nextSpawn, nextId = 10, loadAt = -1;

        public TankGame(int seed)
        {
            this.seed = seed;
            for (int i = 0; i < 20; i++) order[i] = i;
            new Dice(Dice.Mix((ulong)(uint)seed, 11)).Shuffle(order);
            Load();
        }

        void Say(TankEvent what, int cell, int who = -1, int value = 0) => events.Add(new Happening { what = what, cell = cell, who = who, value = value });
        public static int Beside(int cell, int dir)
        {
            int x = cell % W + Dx[dir], y = cell / W + Dy[dir];
            return x < 0 || y < 0 || x >= W || y >= H ? -1 : y * W + x;
        }

        void Load()
        {
            map = TankMap.All[order[stage]];
            dice = new Dice(Dice.Mix((ulong)(uint)seed, (ulong)(100 + stage)));
            enemies.Clear(); shells.Clear(); items.Clear(); coming.Clear(); pads.Clear();
            Array.Clear(hidden, 0, Cells);
            var walls = new List<int>();
            for (int c = 0; c < Cells; c++)
            {
                char k = map.cells[c];
                grid[c] = k == '#' ? Steel : k == 'X' ? Brick : Floor;
                if (c >= Cells / 2) continue;
                if (k == 'X') walls.Add(c);
                if (k == 'E') pads.Add(c);
            }
            // The same gifts behind mirrored walls.
            dice.Shuffle(walls);
            TankItem[] bag = { TankItem.Coin, TankItem.Coin, TankItem.Coin, TankItem.Coin, TankItem.Gem, TankItem.Gem, TankItem.Repair, TankItem.Repair, TankItem.Shield, TankItem.Speed, TankItem.Fire, TankItem.Rapid, TankItem.Mystery };
            for (int i = 0; i < bag.Length && i < walls.Count; i++) hidden[walls[i]] = hidden[Cells - 1 - walls[i]] = bag[i];
            for (int k = 0; k < 4; k++)
                for (int n = 0; n < map.enemies[k] / 2; n++) coming.Add((k, dice.Below(100) < 40 ? bag[dice.Below(bag.Length)] : TankItem.None));
            int bosses = map.enemies[Boss] / 2, plain = coming.Count - bosses;
            for (int i = plain - 1; i > 0; i--) { int j = dice.Below(i + 1); (coming[i], coming[j]) = (coming[j], coming[i]); }
            next = 0;
            foreach (var p in players)
            {
                p.hp = 0;
                Place(p, spawn[p.id]);
                p.safeUntil = tick + StartTicks + SafeTicks;
            }
            startsAt = tick + StartTicks;
            arenaEnds = startsAt + ArenaTicks;
            nextSpawn = startsAt;
            Say(TankEvent.ArenaStart, 0, -1, stage);
        }

        void Place(Player p, int cell)
        {
            p.cell = cell; p.to = -1; p.moved = 0; p.hp = FullHp; p.reload = 0;
            p.dir = p.id == 0 ? 3 : 1;
            p.shieldUntil = p.speedUntil = p.fireUntil = p.rapidUntil = 0;
            p.safeUntil = tick + SafeTicks;
        }

        /// <summary>The tank that stands on this cell or is driving into it.</summary>
        public Tank At(int cell)
        {
            foreach (var p in players) if (p.Alive && (p.cell == cell || p.to == cell)) return p;
            foreach (var e in enemies) if (e.Alive && (e.cell == cell || e.to == cell)) return e;
            return null;
        }
        public bool Free(int cell) => cell >= 0 && grid[cell] == Floor && At(cell) == null;
        static int Apart(int a, int b) => Math.Abs(a % W - b % W) + Math.Abs(a / W - b / W);

        // ── one tick ────────────────────────────────────────────────────────────────────────────
        public void Tick()
        {
            events.Clear();
            if (over) return;
            tick++;
            if (loadAt >= 0)
            {
                if (tick >= MatchTicks) { over = true; return; }
                if (tick < loadAt) return;
                loadAt = -1;
                stage++;
                Load();
                return;
            }
            if (tick >= MatchTicks) { over = true; return; }
            if (Still) return;
            Spawn();
            int first = tick & 1;       // nobody is always the first to move
            for (int i = 0; i < 2; i++) Act(players[i ^ first]);
            for (int i = 0; i < enemies.Count; i++) if (enemies[i].Alive) Act(enemies[i]);
            Fly();
            Collect(first);
            if (tick < arenaEnds && EnemiesLeft > 0) return;
            Say(TankEvent.ArenaOver, 0, -1, EnemiesLeft == 0 ? 1 : 0);
            shells.Clear();
            if (stage == order.Length - 1) over = true; else loadAt = tick + BreakTicks;
        }

        void Spawn()
        {
            if (next >= coming.Count || tick < nextSpawn) return;
            int active = 0;
            foreach (var e in enemies) if (e.Alive) active++;
            if (active > MostEnemies - 2) return;
            int start = dice.Below(pads.Count);
            for (int i = 0; i < pads.Count; i++)
            {
                int a = pads[(start + i) % pads.Count], b = Cells - 1 - a;
                if (!Free(a) || !Free(b)) continue;
                bool near = false;
                foreach (var p in players) if (p.Alive && (Apart(p.cell, a) <= 2 || Apart(p.cell, b) <= 2)) near = true;
                if (near) continue;
                var (kind, drops) = coming[next++];
                for (int k = 0; k < 2; k++)
                {
                    int cell = k == 0 ? a : b;
                    enemies.Add(new Enemy { id = nextId++, kind = kind, cell = cell, dir = (cell / W < H / 2) ? 3 : 1, hp = EnemyHp[kind], reload = 30, wakes = tick + 20, drops = drops });
                    Say(TankEvent.Spawned, cell, nextId - 1, kind);
                }
                nextSpawn = tick + (next < 2 ? 1 : 30);
                return;
            }
            nextSpawn = tick + 10;
        }

        // Drives on; true when it stands on the middle of a cell and may choose.
        bool Drive(Tank t, int want, int pace)
        {
            if (t.to >= 0)
            {
                if (want != 0 && want != t.dir && (want + t.dir) % 2 == 0)      // straight back
                {
                    (t.cell, t.to) = (t.to, t.cell);
                    t.moved = Unit - t.moved;
                    t.dir = want;
                }
                t.moved += pace;
                if (t.moved < Unit) return false;
                pace = t.moved - Unit;
                t.cell = t.to;
                t.to = -1; t.moved = 0;
            }
            if (want == 0) return true;
            t.dir = want;
            int n = Beside(t.cell, want);
            if (!Free(n)) return true;
            t.to = n;
            t.moved = Math.Min(pace, Unit - 1);
            return true;
        }

        void Act(Player p)
        {
            if (!p.Alive)
            {
                if (tick < p.respawnAt) return;
                int at = Safe(p.id);
                if (at < 0) return;
                Place(p, at);
                Say(TankEvent.Spawned, at, p.id);
                return;
            }
            if (p.reload > 0) p.reload--;
            Drive(p, p.want, tick < p.speedUntil ? FastPace : Pace);
            if (!p.fire || p.reload > 0) return;
            p.safeUntil = 0;
            p.reload = tick < p.rapidUntil ? FastReload : Reload;
            Shoot(p, tick < p.fireUntil ? Damage + 10 : Damage);
        }

        // The own corner, or the nearest free cell to it with no enemy close by; the same search from both corners.
        int Safe(int seat)
        {
            for (int pass = 0; pass < 2; pass++)
                for (int far = 0; far < 12; far++)
                    for (int i = 0; i < Cells; i++)
                    {
                        int c = seat == 0 ? i : Cells - 1 - i;
                        if (Apart(c, spawn[seat]) != far || !Free(c)) continue;
                        bool near = false;
                        if (pass == 0)
                        {
                            foreach (var e in enemies) if (e.Alive && Apart(e.cell, c) <= 2) near = true;
                            if (players[1 - seat].Alive && Apart(players[1 - seat].cell, c) <= 3) near = true;
                        }
                        if (!near) return c;
                    }
            return -1;
        }

        void Shoot(Tank t, int damage)
        {
            shells.Add(new Shell { id = nextId++, x = t.X, y = t.Y, dir = t.dir, owner = t.id, damage = damage });
            Say(TankEvent.Fired, t.Near, t.id, damage);
        }

        void Fly()
        {
            for (int part = 0; part < 2; part++)
                foreach (var s in shells)
                {
                    if (s.gone) continue;
                    s.x += Dx[s.dir] * ShellPace / 2;
                    s.y += Dy[s.dir] * ShellPace / 2;
                    if (s.x < -Unit / 2 || s.y < -Unit / 2 || s.x >= W * Unit - Unit / 2 || s.y >= H * Unit - Unit / 2) { s.gone = true; continue; }
                    int c = (s.y + Unit / 2) / Unit * W + (s.x + Unit / 2) / Unit;
                    if (grid[c] != Floor) { s.gone = true; Wall(c, s); continue; }
                    foreach (var p in players) if (!s.gone && p.id != s.owner && p.Alive && Touches(s, p)) { s.gone = true; Hit(p, s); }
                    for (int i = 0; i < enemies.Count && !s.gone; i++) if (enemies[i].id != s.owner && enemies[i].Alive && Touches(s, enemies[i])) { s.gone = true; if (s.owner < 2) Hit(enemies[i], s); }
                }
            shells.RemoveAll(s => s.gone);
        }

        static bool Touches(Shell s, Tank t) => Math.Abs(s.x - t.X) < 420 && Math.Abs(s.y - t.Y) < 420;

        void Wall(int c, Shell s)
        {
            if (grid[c] == Steel) { Say(TankEvent.SteelHit, c, s.owner, s.dir); return; }
            if (grid[c] == Brick) { grid[c] = Cracked; Say(TankEvent.WallHit, c, s.owner, s.dir); return; }
            grid[c] = Floor;
            Say(TankEvent.BrickGone, c, s.owner);
            if (s.owner < 2) { players[s.owner].score += 5; players[s.owner].bricks++; }
            if (hidden[c] != TankItem.None) Drop(hidden[c], c);
            hidden[c] = TankItem.None;
        }

        void Drop(TankItem kind, int cell)
        {
            items.Add(new Item { id = nextId++, cell = cell, kind = kind, until = tick + ItemTicks });
            Say(TankEvent.ItemShown, cell, items[items.Count - 1].id, (int)kind);
        }

        void Hit(Player p, Shell s)
        {
            if (tick < p.safeUntil) { Say(TankEvent.Absorbed, p.Near, p.id); return; }
            if (tick < p.shieldUntil) { p.shieldUntil = 0; Say(TankEvent.Absorbed, p.Near, p.id); return; }
            p.hp = Math.Max(0, p.hp - s.damage);
            Say(TankEvent.TankHit, p.Near, p.id, s.damage);
            if (p.hp > 0) return;
            p.deaths++;
            p.respawnAt = tick + RespawnTicks;
            Say(TankEvent.TankDead, p.Near, p.id, s.owner);
            if (s.owner > 1) return;
            players[s.owner].score += 250;
            players[s.owner].rivalKills++;
        }

        void Hit(Enemy e, Shell s)
        {
            int dealt = Math.Min(e.hp, s.damage);
            if (tick - e.hurtAt[s.owner] > AssistTicks) e.hurt[s.owner] = 0;
            e.hurt[s.owner] += dealt;
            e.hurtAt[s.owner] = tick;
            e.hp -= dealt;
            Say(TankEvent.TankHit, e.Near, e.id, dealt);
            if (e.hp > 0) return;
            Say(TankEvent.TankDead, e.Near, e.id, s.owner);
            players[s.owner].score += EnemyPoints[e.kind];
            players[s.owner].kills++;
            int o = 1 - s.owner;
            if (e.hurt[o] >= 25 && tick - e.hurtAt[o] <= AssistTicks) players[o].score += 30;
            if (e.drops != TankItem.None) Drop(e.drops, e.Near);
        }

        public static int PointsOf(TankItem k) => k == TankItem.Coin ? 25 : k == TankItem.Gem ? 75 : k == TankItem.Repair ? 20 : k == TankItem.Shield || k == TankItem.Speed ? 30 : k == TankItem.Mystery ? 50 : 40;
        public static int PointsOf(int enemy) => EnemyPoints[enemy];
        public static int HpOf(int enemy) => EnemyHp[enemy];

        void Collect(int first)
        {
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                for (int k = 0; k < 2; k++)
                {
                    var p = players[k ^ first];
                    if (!p.Alive || p.Near != it.cell) continue;
                    Take(p, it);
                    it.until = 0;
                    break;
                }
                if (it.until > 0 && tick >= it.until) { Say(TankEvent.ItemGone, it.cell, it.id); it.until = 0; }
            }
            items.RemoveAll(x => x.until == 0);
        }

        void Take(Player p, Item it)
        {
            p.score += PointsOf(it.kind);
            p.gifts++;
            Say(TankEvent.Picked, it.cell, p.id, (int)it.kind);
            var kind = it.kind;
            if (kind == TankItem.Mystery) kind = TankItem.Repair + (int)((uint)(seed ^ stage * 7) % 3);      // the same for both
            switch (kind)
            {
                case TankItem.Repair: p.hp = Math.Min(FullHp, p.hp + 50); break;
                case TankItem.Shield: p.shieldUntil = tick + BoostTicks; break;
                case TankItem.Speed: p.speedUntil = tick + BoostTicks; break;
                case TankItem.Fire: p.fireUntil = tick + BoostTicks; break;
                case TankItem.Rapid: p.rapidUntil = tick + BoostTicks; break;
            }
        }

        // ── ways ────────────────────────────────────────────────────────────────────────────────
        readonly int[][] ways = { new int[Cells], new int[Cells] };
        readonly int[] waysAt = { -99, -99 };
        readonly List<int>[] rings = new List<int>[8];

        /// <summary>Cells to drive from everywhere to <paramref name="goal"/>; a wall that breaks counts as three more.</summary>
        public void Ways(int goal, int[] into)
        {
            for (int i = 0; i < Cells; i++) into[i] = int.MaxValue;
            for (int i = 0; i < 8; i++) if (rings[i] == null) rings[i] = new List<int>(); else rings[i].Clear();
            into[goal] = 0;
            rings[0].Add(goal);
            for (int far = 0, empty = 0; empty < 6; far++)
            {
                var ring = rings[far & 7];
                empty = ring.Count == 0 ? empty + 1 : 0;
                for (int i = 0; i < ring.Count; i++)
                {
                    int c = ring[i];
                    if (into[c] != far) continue;
                    int cost = far + (grid[c] == Brick ? 4 : grid[c] == Cracked ? 3 : 1);      // to come out of this cell towards the goal it has to be open
                    for (int d = 1; d < 5; d++)
                    {
                        int n = Beside(c, d);
                        if (n < 0 || grid[n] == Steel || into[n] <= cost) continue;
                        into[n] = cost;
                        rings[cost & 7].Add(n);
                    }
                }
                ring.Clear();
            }
        }

        int[] ToPlayer(int seat)
        {
            if (tick - waysAt[seat] >= 10) { Ways(players[seat].Near, ways[seat]); waysAt[seat] = tick; }
            return ways[seat];
        }

        /// <summary>The direction in which <paramref name="to"/> lies in plain sight of <paramref name="from"/>, or 0.</summary>
        public int Sees(int from, int to, int most = 25)
        {
            int dx = to % W - from % W, dy = to / W - from / W;
            if (from == to || dx != 0 && dy != 0 || Math.Abs(dx + dy) > most) return 0;
            int d = dx > 0 ? 2 : dx < 0 ? 4 : dy > 0 ? 3 : 1;
            for (int c = Beside(from, d); c != to; c = Beside(c, d)) if (grid[c] != Floor) return 0;
            return d;
        }

        // ── the neutral tanks ───────────────────────────────────────────────────────────────────
        void Act(Enemy e)
        {
            if (tick < e.wakes) return;
            if (e.reload > 0) e.reload--;
            if (e.strikeAt > 0)     // the boss has given its warning
            {
                if (tick < e.strikeAt) return;
                e.strikeAt = 0;
                e.reload = EnemyReload[e.kind];
                Shoot(e, EnemyDamage[e.kind]);
                return;
            }
            if (e.to >= 0) { Drive(e, e.dir, 0); if (e.to >= 0) { e.moved += EnemyPace[e.kind]; if (e.moved < Unit) return; e.cell = e.to; e.to = -1; e.moved = 0; } }
            // On the middle of a cell: somebody in sight?
            int look = 0, near = 99;
            for (int k = 0; k < 2; k++)
            {
                var p = players[(e.id + k) & 1];        // of a mirrored pair each prefers another player
                if (!p.Alive) continue;
                int d = Sees(e.cell, p.Near, 9), far = Apart(e.cell, p.Near);
                if (d != 0 && far < near) { look = d; near = far; }
            }
            if (look != 0)
            {
                if (e.dir != look || e.aimAt == 0) { e.dir = look; e.aimAt = tick + 8; }
                if (e.reload == 0 && tick >= e.aimAt)
                {
                    if (e.kind == Boss) { e.strikeAt = tick + 14; Say(TankEvent.Warned, e.cell, e.id); return; }
                    e.reload = EnemyReload[e.kind];
                    Shoot(e, EnemyDamage[e.kind]);
                }
                if (e.kind != Scout || dice.Below(100) >= 12) return;       // a scout does not stand for long
            }
            else e.aimAt = 0;
            Go(e, Choose(e, look));
        }

        int Choose(Enemy e, int look)
        {
            int seat = -1, best = int.MaxValue;
            for (int k = 0; k < 2; k++)
            {
                int s = (e.id + k) & 1;
                if (!players[s].Alive) continue;
                int far = ToPlayer(s)[e.cell];
                if (far < best) { best = far; seat = s; }
            }
            int hunts = e.kind == Scout ? 45 : e.kind == Standard ? 70 : 85;
            if (look == 0 && seat >= 0 && best < 30 && dice.Below(100) < hunts)
            {
                int d0 = 0, least = best;
                for (int d = 1; d < 5; d++)
                {
                    int n = Beside(e.cell, d);
                    if (n >= 0 && grid[n] != Steel && ways[seat][n] < least) { least = ways[seat][n]; d0 = d; }
                }
                if (d0 != 0) return d0;
            }
            // Otherwise it wanders: mostly straight on, seldom back.
            int back = (e.dir + 1) % 4 + 1, pick = 0, total = 0;
            for (int d = 1; d < 5; d++)
            {
                if (!Free(Beside(e.cell, d))) continue;
                int w = d == e.dir ? 6 : d == back ? 1 : 3;
                total += w;
                if (dice.Below(total) < w) pick = d;
            }
            return pick;
        }

        void Go(Enemy e, int d)
        {
            if (d == 0) return;
            int n = Beside(e.cell, d);
            e.dir = d;
            if (n >= 0 && (grid[n] == Brick || grid[n] == Cracked)) { if (e.reload == 0) { e.reload = EnemyReload[e.kind]; Shoot(e, EnemyDamage[e.kind]); } return; }
            if (Free(n)) { e.to = n; e.moved = 0; }
        }

        // ── the end ─────────────────────────────────────────────────────────────────────────────
        /// <summary>Above zero: seat 0 is ahead. Points, rival tanks, neutral tanks, fewer losses.</summary>
        public int Compare()
        {
            Player a = players[0], b = players[1];
            int c = a.score.CompareTo(b.score);
            if (c == 0) c = a.rivalKills.CompareTo(b.rivalKills);
            if (c == 0) c = a.kills.CompareTo(b.kills);
            return c != 0 ? c : b.deaths.CompareTo(a.deaths);
        }

        public int Check()
        {
            unchecked
            {
                int h = tick * 31 + stage;
                foreach (var p in players) h = (((h * 31 + p.X) * 31 + p.Y) * 31 + p.hp) * 31 + p.score;
                foreach (var e in enemies) h = ((h * 31 + e.X) * 31 + e.Y) * 31 + e.hp;
                return h * 31 + shells.Count;
            }
        }
    }

    /// <summary>The AI rival: it drives and fires through the same input as a player, and is never stronger or tougher.</summary>
    public sealed class TankAi
    {
        public static readonly string[] Levels = { "Beginner", "Easy", "Medium", "Hard", "Expert" };
        static readonly int[] Slow = { 16, 11, 7, 3, 1 }, Miss = { 50, 32, 18, 5, 0 }, Dodge = { 0, 15, 40, 75, 100 };
        readonly int level, seat;
        readonly Dice dice;
        readonly int[] ways = new int[TankGame.Cells], back = new int[TankGame.Cells];
        int goal = -1, plan, react, wait, side, dodgedShell;

        public TankAi(int level, int seat, ulong seed) { this.level = level; this.seat = seat; dice = new Dice(seed); }

        /// <summary>Sets the seat's input for the next tick.</summary>
        public void Think(TankGame g)
        {
            var me = g.players[seat];
            me.fire = false;
            if (!me.Alive || g.Still) { me.want = 0; goal = -1; return; }
            if (side > 0) { side--; return; }
            if (Threat(g, me)) return;
            if (me.to >= 0 && tickOf(g) % 3 != 0) { me.fire = Lane(g, me) && --react < 0; return; }
            if (wait > 0) { wait--; me.want = 0; me.fire = Lane(g, me) && --react < 0; return; }
            // Somebody in sight: turn to them and fire.
            int at = me.Near, look = 0, near = 99, target = -1;
            foreach (var t in Others(g))
            {
                int d = g.Sees(at, t.Near, 10), far = Far(at, t.Near);
                if (d == 0 || far > near) continue;
                if (t is TankGame.Player p && g.tick < p.safeUntil) continue;
                look = d; near = far; target = t.id;
            }
            if (look != 0 && target >= 0)
            {
                if (me.dir != look) { me.want = look; react = Slow[level] + dice.Below(4); if (dice.Below(100) < Miss[level]) wait = 10; return; }
                me.fire = --react < 0;
                // Keeps its distance while it fires.
                me.want = near > 4 ? look : 0;
                if (me.to < 0 && me.want == 0) return;
                if (near > 4) return;
            }
            if (goal < 0 || g.tick >= plan || at == goal) Plan(g, me);
            if (goal < 0) { me.want = 0; return; }
            g.Ways(goal, back);
            int dir = 0, least = back[me.cell];
            for (int d = 1; d < 5; d++)
            {
                int n = TankGame.Beside(me.cell, d);
                if (n < 0 || g.grid[n] == TankGame.Steel || back[n] >= least || back[n] == int.MaxValue) continue;
                least = back[n]; dir = d;
            }
            if (dice.Below(1000) < Miss[level] * 3) wait = 6 + dice.Below(10);
            me.want = dir;
            if (dir == 0) return;
            int c = TankGame.Beside(me.cell, dir);
            if (g.grid[c] != TankGame.Floor) me.fire = me.dir == dir;
            else if (g.At(c) is TankGame.Tank t2 && t2 != me) { me.fire = me.dir == dir; if (dice.Below(100) < 10) { me.want = dice.Below(4) + 1; side = 6; } }
        }

        static int tickOf(TankGame g) => g.tick;
        static int Far(int a, int b) => Math.Abs(a % TankGame.W - b % TankGame.W) + Math.Abs(a / TankGame.W - b / TankGame.W);

        IEnumerable<TankGame.Tank> Others(TankGame g)
        {
            if (g.players[1 - seat].Alive) yield return g.players[1 - seat];
            foreach (var e in g.enemies) if (e.Alive) yield return e;
        }

        // Is something worth a shell in front of the gun?
        bool Lane(TankGame g, TankGame.Player me)
        {
            foreach (var t in Others(g)) if (g.Sees(me.Near, t.Near, 10) == me.dir) return true;
            react = Slow[level];
            return false;
        }

        // A shell on its way here: out of its lane, if this level is quick enough.
        bool Threat(TankGame g, TankGame.Player me)
        {
            foreach (var s in g.shells)
            {
                if (s.owner == seat || s.id == dodgedShell) continue;
                int dx = me.X - s.x, dy = me.Y - s.y, along = dx * TankGame.Dx[s.dir] + dy * TankGame.Dy[s.dir], off = Math.Abs(dx * TankGame.Dy[s.dir]) + Math.Abs(dy * TankGame.Dx[s.dir]);
                if (off > 420 || along < 0 || along > 6000) continue;
                dodgedShell = s.id;
                if (dice.Below(100) >= Dodge[level]) continue;
                int turn = dice.Below(2);
                for (int k = 0; k < 2; k++)
                {
                    int d = (s.dir + (((k + turn) & 1) == 0 ? 0 : 2)) % 4 + 1;
                    if (!g.Free(TankGame.Beside(me.cell, d))) continue;
                    me.want = d;
                    side = 3;
                    goal = -1;
                    return true;
                }
            }
            return false;
        }

        void Plan(TankGame g, TankGame.Player me)
        {
            // The ways out from here: symmetric enough to serve as the ways back.
            g.Ways(me.Near, ways);
            plan = g.tick + 20 + Slow[level] * 3;
            goal = -1;
            float best = 0;
            void Try(int cell, float worth)
            {
                if (ways[cell] == int.MaxValue || cell == me.Near || g.grid[cell] != TankGame.Floor) return;
                float v = worth / (ways[cell] + 3f) * (1 + dice.Unit() * (level < 2 ? 1.2f : .2f));
                if (v > best) { best = v; goal = cell; }
            }
            foreach (var i in g.items)
                if ((i.until - g.tick) * TankGame.Pace / TankGame.Unit > ways[i.cell])
                    Try(i.cell, TankGame.PointsOf(i.kind) + (i.kind == TankItem.Repair ? (TankGame.FullHp - me.hp) * (level > 1 ? 2 : 0) : i.kind > TankItem.Repair && level > 1 ? 40 : 0));
            foreach (var t in Others(g))
            {
                float worth = t is TankGame.Enemy e ? TankGame.PointsOf(e.kind) * 25f / Math.Max(25, e.hp) * 1.4f : level > 1 ? 250 * 25f / t.hp * (level > 2 ? 2.4f : 1.6f) : 60;
                for (int d = 1; d < 5; d++)
                {
                    int c = TankGame.Beside(t.Near, d);
                    for (int far = 1; c >= 0 && g.grid[c] == TankGame.Floor && far < 7; far++, c = TankGame.Beside(c, d)) Try(c, worth * (far < 2 ? .6f : 1));
                }
                Try(t.Near, worth * .5f);
            }
            if (goal < 0) goal = TankGame.Cells / 2;
        }
    }
}

using System;
using System.Collections.Generic;

namespace GamesPanda.MiniGames
{
    public enum BombItem { None, Silver, Gold, Diamond, Mystery, Trophy, Crown, ExtraBomb, Fire, Speed, Shield, Life }

    public enum BombEvent { Placed, Blast, BrickGone, ItemShown, Picked, Hurt, ShieldLost, Out, Respawn, EnemyHurt, EnemyDead, BossWarns, BossStrikes }

    /// <summary>
    /// One round of Bomb Battle 3D (owner's specification v1.2, sections 2 and 6) in plain C#: 21 x 13 cells, 20 ticks a
    /// second, positions in thousandths of a cell. Player 0 starts top left, player 1 (the rival) bottom right; in
    /// Adventure there is no rival.
    /// </summary>
    public sealed class BombGame
    {
        public const int W = 21, H = 13, Cells = W * H, Unit = 1000, TickRate = 20, RoundTicks = 180 * TickRate;
        public const int Fuse = 50, FlameTicks = 8, SafeTicks = 60, BossWarning = 20;
        public const byte Floor = 0, Pillar = 1, Brick = 2, Burning = 3;
        /// <summary>Directions: 0 stand, 1 up, 2 right, 3 down, 4 left.</summary>
        public static readonly int[] Dx = { 0, 0, 1, 0, -1 }, Dy = { 0, -1, 0, 1, 0 };
        static readonly int[] Paces = { 0, 150, 175, 200 };      // units a tick by speed tier: 3, 3.5 and 4 cells a second

        public sealed class Player
        {
            public int id, x, y, facing = 3, lives = 3, bombs = 1, range = 1, speed = 1, live, score;
            public int safeUntil, speedUntil, bricks, selfHits, hits, kills;
            public bool shield, moving, alive = true;
            public int Cell => Cell(x, y);
            public int Pace => Paces[speed];
            // this tick's input
            public int want;
            public bool place;
        }

        public sealed class Bomb { public int cell, owner, at, range; public bool gone; }

        public sealed class Enemy
        {
            public char kind;
            public int x, y, dir, hp, blast = -1, hurtUntil, strikeAt, nextStrike;
            public bool Alive => hp > 0;
            public int Cell => Cell(x, y);
        }

        public struct Happening { public BombEvent what; public int cell, who, value; }

        public static int Cell(int x, int y) => (y + Unit / 2) / Unit * W + (x + Unit / 2) / Unit;
        public static int HpOf(char k) => k == 'R' ? 2 : k == 'A' || k == 'D' ? 3 : k == 'B' ? 5 : 1;
        public static int PointsOf(char k) => k == 'S' ? 25 : k == 'O' ? 50 : k == 'G' ? 75 : k == 'R' ? 100 : k == 'A' ? 150 : k == 'D' ? 200 : 500;
        public static int PaceOf(char k) => k == 'S' ? 50 : k == 'O' ? 75 : k == 'G' ? 65 : k == 'R' ? 85 : k == 'A' ? 70 : k == 'D' ? 105 : 60;
        public static int PointsOf(BombItem i)
        {
            switch (i)
            {
                case BombItem.Silver: return 10;
                case BombItem.Gold: return 25;
                case BombItem.Diamond: return 50;
                case BombItem.Mystery: return 75;
                case BombItem.Trophy: return 100;
                case BombItem.Crown: return 150;
                case BombItem.Shield: case BombItem.Life: return 30;
                case BombItem.None: return 0;
                default: return 20;
            }
        }

        public readonly int map;
        public readonly bool solo;
        public readonly byte[] grid = new byte[Cells];
        public readonly BombItem[] items = new BombItem[Cells];         // visible on the floor
        public readonly int[] flameUntil = new int[Cells], flameOwners = new int[Cells], flameBlast = new int[Cells];
        public readonly Player[] players;
        public readonly List<Bomb> bombs = new List<Bomb>();
        public readonly List<Enemy> enemies = new List<Enemy>();
        public readonly List<Happening> events = new List<Happening>();     // of the last tick
        public int tick, blasts;
        public bool over;
        /// <summary>The player who outlived the other, or -1.</summary>
        public int survivor = -1;

        readonly BombItem[] hidden = new BombItem[Cells];
        readonly int[] spawn = { 0, Cells - 1 };
        readonly Random random;
        readonly int[] toPlayers = new int[Cells], toPlayersGhost = new int[Cells];
        readonly int[] danger = new int[Cells];
        int dangerTick = -1;

        public BombGame(int map, int seed, bool solo)
        {
            this.map = map;
            this.solo = solo;
            random = new Random(seed);
            string[] rows = BombMaps.Rows[map];
            for (int i = 0; i < Cells; i++)
            {
                char c = rows[i / W][i % W];
                flameUntil[i] = -1;
                if (c == '#') grid[i] = Pillar;
                else if (c == 'X') grid[i] = Brick;
                else if (c == '1') spawn[0] = i;
                else if (c == '2') spawn[1] = i;
                else if (c != '.') enemies.Add(new Enemy { kind = c, hp = HpOf(c), x = i % W * Unit, y = i / W * Unit, nextStrike = 60 });
            }
            players = new Player[solo ? 1 : 2];
            for (int p = 0; p < players.Length; p++) players[p] = new Player { id = p, x = spawn[p] % W * Unit, y = spawn[p] / W * Unit, safeUntil = SafeTicks };
            HideItems(new Random(seed ^ 0x5bd1e995));
        }

        /// <summary>The same gifts behind mirrored bricks, so neither half is richer.</summary>
        void HideItems(Random r)
        {
            var pairs = new List<int>();
            for (int i = 0; i < Cells / 2; i++) if (grid[i] == Brick) pairs.Add(i);
            var bag = new List<BombItem>();
            void Add(double share, params BombItem[] kinds)
            {
                int count = (int)Math.Round(pairs.Count * share);
                for (int k = 0; k < count; k++) bag.Add(kinds[r.Next(kinds.Length)]);
            }
            Add(.15, BombItem.ExtraBomb, BombItem.Fire);
            Add(.15, BombItem.Silver, BombItem.ExtraBomb, BombItem.Fire);
            Add(.15, BombItem.Gold, BombItem.Speed);
            Add(.10, BombItem.Diamond, BombItem.Shield, BombItem.Life);
            Add(.04, BombItem.Mystery, BombItem.Trophy);
            if (r.Next(100) < pairs.Count) bag.Add(BombItem.Crown);
            while (bag.Count < pairs.Count) bag.Add(BombItem.None);
            for (int i = bag.Count - 1; i > 0; i--) { int j = r.Next(i + 1); (bag[i], bag[j]) = (bag[j], bag[i]); }
            for (int i = 0; i < pairs.Count; i++) hidden[pairs[i]] = hidden[Cells - 1 - pairs[i]] = bag[i];
        }

        public int SecondsLeft => Math.Max(0, (RoundTicks - tick + TickRate - 1) / TickRate);
        public int EnemiesLeft { get { int n = 0; foreach (var e in enemies) if (e.Alive) n++; return n; } }
        public Bomb BombAt(int cell) { foreach (var b in bombs) if (!b.gone && b.cell == cell) return b; return null; }
        void Say(BombEvent what, int cell, int who = -1, int value = 0) => events.Add(new Happening { what = what, cell = cell, who = who, value = value });

        public static int Beside(int cell, int dir)
        {
            int x = cell % W + Dx[dir], y = cell / W + Dy[dir];
            return x < 0 || y < 0 || x >= W || y >= H ? -1 : y * W + x;
        }

        public bool Open(int cell, bool ghost = false) =>
            cell >= 0 && (grid[cell] == Floor || ghost && grid[cell] != Pillar) && BombAt(cell) == null;

        bool OpenFor(Player p, int cell)
        {
            if (!Open(cell)) return false;
            foreach (var o in players) if (o != p && o.alive && o.Cell == cell) return false;
            return true;
        }

        // ── one tick ────────────────────────────────────────────────────────────────────────────
        public void Tick()
        {
            if (over) return;
            events.Clear();
            tick++;
            foreach (var p in players)
            {
                if (!p.alive) continue;
                if (p.speedUntil > 0 && tick >= p.speedUntil) { p.speed = 1; p.speedUntil = 0; }
                Move(p);
                if (p.place) Place(p);
                p.place = false;
            }
            if (tick % 5 == 1) { Field(toPlayers, false); Field(toPlayersGhost, true); }
            foreach (var e in enemies) if (e.Alive) Walk(e);
            Detonate();
            Burn();
            Hurt();
            Pick();
            End();
        }

        void Move(Player p)
        {
            p.moving = false;
            if (p.want < 1 || p.want > 4) return;
            p.facing = p.want;
            int pace = p.Pace, cell = p.Cell, cx = cell % W * Unit, cy = cell / W * Unit;
            bool across = Dx[p.want] != 0;
            int side = across ? p.y - cy : p.x - cx, next = Beside(cell, p.want);
            bool open = next >= 0 && OpenFor(p, next);
            if (!open && Math.Abs(side) > 220)
            {
                // Between two lanes with this one shut: slip round the corner into the other.
                int other = Beside(cell, across ? side > 0 ? 3 : 1 : side > 0 ? 2 : 4);
                if (other >= 0 && OpenFor(p, other) && Beside(other, p.want) >= 0 && OpenFor(p, Beside(other, p.want)))
                {
                    if (across) p.y += Math.Sign(side) * pace; else p.x += Math.Sign(side) * pace;
                    p.moving = true;
                    return;
                }
            }
            int ahead = across ? (p.x - cx) * Dx[p.want] : (p.y - cy) * Dy[p.want];
            if (!open && ahead >= 0) return;
            if (side != 0)
            {
                int fix = Math.Min(pace, Math.Abs(side));
                if (across) p.y -= Math.Sign(side) * fix; else p.x -= Math.Sign(side) * fix;
                pace -= fix;
                p.moving = true;
            }
            if (!open) pace = Math.Min(pace, -ahead);
            if (pace <= 0) return;
            p.x += Dx[p.want] * pace;
            p.y += Dy[p.want] * pace;
            p.moving = true;
        }

        public bool CanPlace(Player p) => p.alive && p.live < p.bombs && BombAt(p.Cell) == null && grid[p.Cell] == Floor && flameUntil[p.Cell] < tick;

        void Place(Player p)
        {
            if (!CanPlace(p)) return;
            bombs.Add(new Bomb { cell = p.Cell, owner = p.id, at = tick + Fuse, range = p.range });
            p.live++;
            dangerTick = -1;
            Say(BombEvent.Placed, p.Cell, p.id);
        }

        /// <summary>The cells a blast from here reaches, the centre first.</summary>
        public void Rays(int cell, int range, List<int> into)
        {
            into.Add(cell);
            for (int d = 1; d <= 4; d++)
                for (int k = 0, c = cell; k < range; k++)
                {
                    c = Beside(c, d);
                    if (c < 0 || grid[c] == Pillar) break;
                    into.Add(c);
                    if (grid[c] == Brick || grid[c] == Burning) break;
                }
        }

        readonly List<int> ray = new List<int>();
        readonly Dictionary<int, int> brickOwners = new Dictionary<int, int>();

        void Detonate()
        {
            var due = new Queue<Bomb>();
            foreach (var b in bombs) if (tick >= b.at || flameUntil[b.cell] >= tick) { b.gone = true; due.Enqueue(b); }
            if (due.Count == 0) return;
            blasts++;
            dangerTick = -1;
            brickOwners.Clear();
            var fresh = new HashSet<int>();
            while (due.Count > 0)
            {
                var b = due.Dequeue();
                players[b.owner].live--;
                ray.Clear();
                Rays(b.cell, b.range, ray);
                foreach (int c in ray)
                {
                    if (grid[c] == Brick) { brickOwners.TryGetValue(c, out int o); brickOwners[c] = o | 1 << b.owner; }
                    flameOwners[c] = (fresh.Add(c) && flameUntil[c] < tick ? 0 : flameOwners[c]) | 1 << b.owner;
                    flameUntil[c] = tick + FlameTicks;
                    flameBlast[c] = blasts;
                    foreach (var o in bombs) if (!o.gone && o.cell == c) { o.gone = true; due.Enqueue(o); }
                }
                Say(BombEvent.Blast, b.cell, b.owner, b.range);
            }
            bombs.RemoveAll(b => b.gone);
            foreach (var kv in brickOwners)
            {
                grid[kv.Key] = Burning;
                Share(kv.Value, 5, kv.Key);
                foreach (var p in players) if ((kv.Value & 1 << p.id) != 0) p.bricks++;
                Say(BombEvent.BrickGone, kv.Key);
            }
        }

        /// <summary>Points to one player, or split when both did it in the same tick (the odd point goes by turn).</summary>
        void Share(int owners, int points, int cell)
        {
            if (owners == 3 && players.Length == 2)
            {
                int odd = (tick + cell) & 1;
                players[odd].score += points - points / 2;
                players[1 - odd].score += points / 2;
            }
            else foreach (var p in players) if ((owners & 1 << p.id) != 0) p.score += points;
        }

        void Burn()
        {
            for (int i = 0; i < Cells; i++)
            {
                if (grid[i] != Burning || flameUntil[i] >= tick) continue;
                grid[i] = Floor;
                if (hidden[i] == BombItem.None) continue;
                items[i] = hidden[i];
                hidden[i] = BombItem.None;
                Say(BombEvent.ItemShown, i, -1, (int)items[i]);
            }
        }

        static bool Touch(int ax, int ay, int bx, int by) => Math.Abs(ax - bx) < 640 && Math.Abs(ay - by) < 640;

        void Hurt()
        {
            foreach (var e in enemies)
            {
                if (!e.Alive || flameUntil[e.Cell] < tick || e.blast == flameBlast[e.Cell]) continue;
                e.blast = flameBlast[e.Cell];
                e.hurtUntil = tick + 12;
                if (--e.hp > 0) { Say(BombEvent.EnemyHurt, e.Cell, enemies.IndexOf(e)); continue; }
                int owners = flameOwners[e.Cell];
                Share(owners, PointsOf(e.kind), e.Cell);
                foreach (var p in players) if ((owners & 1 << p.id) != 0) p.kills++;
                Say(BombEvent.EnemyDead, e.Cell, enemies.IndexOf(e), PointsOf(e.kind));
            }
            var hit = new int[players.Length];      // 0 no, 1 enemy, 2 own bomb, 3 the rival's bomb
            foreach (var p in players)
            {
                if (!p.alive || tick < p.safeUntil) continue;
                int c = p.Cell;
                if (flameUntil[c] >= tick) hit[p.id] = (flameOwners[c] & ~(1 << p.id)) != 0 ? 3 : 2;
                if (hit[p.id] == 0)
                    foreach (var e in enemies)
                        if (e.Alive && (Touch(e.x, e.y, p.x, p.y) || e.strikeAt == tick && Struck(e, c))) { hit[p.id] = 1; break; }
            }
            foreach (var p in players)
            {
                if (hit[p.id] == 0) continue;
                p.safeUntil = tick + SafeTicks;
                if (p.shield) { p.shield = false; Say(BombEvent.ShieldLost, p.Cell, p.id); continue; }
                p.lives--;
                if (hit[p.id] == 3) { players[1 - p.id].score += 100; players[1 - p.id].hits++; }
                if (hit[p.id] == 2) { p.score -= 50; p.selfHits++; }
                Say(BombEvent.Hurt, p.Cell, p.id, hit[p.id]);
                if (p.lives <= 0) { p.alive = false; Say(BombEvent.Out, p.Cell, p.id); }
                else Respawn(p);
            }
        }

        void Respawn(Player p)
        {
            int[] d = Danger();
            var seen = new HashSet<int> { spawn[p.id] };
            var list = new List<int> { spawn[p.id] };
            for (int k = 0; k < list.Count; k++)
            {
                int c = list[k];
                bool free = OpenFor(p, c) && d[c] == int.MaxValue;
                if (free) foreach (var e in enemies) if (e.Alive && Math.Abs(e.Cell % W - c % W) + Math.Abs(e.Cell / W - c / W) < 3) { free = false; break; }
                if (free)
                {
                    p.x = c % W * Unit; p.y = c / W * Unit;
                    Say(BombEvent.Respawn, c, p.id);
                    return;
                }
                for (int q = 1; q <= 4; q++) { int n = Beside(c, q); if (n >= 0 && grid[n] == Floor && seen.Add(n)) list.Add(n); }
            }
        }

        void Pick()
        {
            for (int k = 0; k < players.Length; k++)
            {
                var p = players[(k + tick) % players.Length];
                int c = p.Cell;
                var item = items[c];
                if (!p.alive || item == BombItem.None) continue;
                items[c] = BombItem.None;
                p.score += PointsOf(item);
                switch (item)
                {
                    case BombItem.ExtraBomb: p.bombs = Math.Min(3, p.bombs + 1); break;
                    case BombItem.Fire: p.range = Math.Min(5, p.range + 1); break;
                    case BombItem.Speed: p.speed = Math.Min(3, p.speed + 1); p.speedUntil = tick + 15 * TickRate; break;
                    case BombItem.Shield: p.shield = true; break;
                    case BombItem.Life: p.lives = Math.Min(3, p.lives + 1); break;
                }
                Say(BombEvent.Picked, c, p.id, (int)item);
            }
        }

        void End()
        {
            int alive = 0;
            foreach (var p in players) if (p.alive) alive++;
            over = alive < players.Length || EnemiesLeft == 0 || tick >= RoundTicks;
            if (!over) return;
            if (!solo && alive == 1)
            {
                survivor = players[0].alive ? 0 : 1;
                players[survivor].score += 300;
            }
            foreach (var p in players) p.score += 100 * Math.Max(0, p.lives);
        }

        /// <summary>Adventure: every enemy gone and still alive.</summary>
        public bool StageCleared => over && EnemiesLeft == 0 && players[0].alive;

        // ── neutral enemies ─────────────────────────────────────────────────────────────────────
        void Field(int[] field, bool ghost)
        {
            for (int i = 0; i < Cells; i++) field[i] = int.MaxValue;
            var q = new Queue<int>();
            foreach (var p in players) if (p.alive && field[p.Cell] != 0) { field[p.Cell] = 0; q.Enqueue(p.Cell); }
            while (q.Count > 0)
            {
                int c = q.Dequeue();
                for (int d = 1; d <= 4; d++)
                {
                    int n = Beside(c, d);
                    if (n < 0 || field[n] != int.MaxValue || !Open(n, ghost)) continue;
                    field[n] = field[c] + 1;
                    q.Enqueue(n);
                }
            }
        }

        bool Struck(Enemy boss, int cell)
        {
            int c = boss.Cell, dx = Math.Abs(c % W - cell % W), dy = Math.Abs(c / W - cell / W);
            return dx <= 1 && dy <= 1;
        }

        /// <summary>Balance: the small enemies keep out of the two start corners, so nobody is caught in the only pocket they
        /// can stand in when the round starts or after a lost life. Dragons and bosses go everywhere.</summary>
        bool Home(Enemy e, int cell)
        {
            if (e.kind == 'D' || e.kind == 'B') return false;
            foreach (int s in spawn) if (Math.Abs(s % W - cell % W) + Math.Abs(s / W - cell / W) <= 3) return true;
            return false;
        }

        /// <summary>Its only way out is through a start corner.</summary>
        bool Shut(Enemy e, int cell)
        {
            for (int d = 1; d <= 4; d++)
            {
                int n = Beside(cell, d);
                if (n >= 0 && Open(n, e.kind == 'G') && !Home(e, n)) return false;
            }
            return true;
        }

        void Walk(Enemy e)
        {
            if (e.kind == 'B')
            {
                if (e.strikeAt == tick) { Say(BombEvent.BossStrikes, e.Cell, enemies.IndexOf(e)); e.nextStrike = tick + 80; return; }
                if (e.strikeAt > tick) return;
                if (tick >= e.nextStrike && toPlayersGhost[e.Cell] <= 2)
                {
                    e.strikeAt = tick + BossWarning;
                    Say(BombEvent.BossWarns, e.Cell, enemies.IndexOf(e));
                    return;
                }
            }
            int pace = PaceOf(e.kind), cell = e.Cell, cx = cell % W * Unit, cy = cell / W * Unit;
            bool centred = e.x == cx && e.y == cy;
            if (centred) e.dir = Choose(e, cell);
            if (e.dir == 0) return;
            // Never step over the middle of the next cell: directions change only there.
            int along = Dx[e.dir] != 0 ? (e.x - cx) * Dx[e.dir] : (e.y - cy) * Dy[e.dir];
            if (along < 0) pace = Math.Min(pace, -along);
            else
            {
                int next = Beside(cell, e.dir);
                if (next < 0 || !Open(next, e.kind == 'G')) { e.dir = e.dir > 2 ? e.dir - 2 : e.dir + 2; if (centred) return; }
                pace = Math.Min(pace, Unit - along);
            }
            e.x += Dx[e.dir] * pace;
            e.y += Dy[e.dir] * pace;
        }

        int Choose(Enemy e, int cell)
        {
            bool ghost = e.kind == 'G';
            int[] field = ghost ? toPlayersGhost : toPlayers;
            int away = field[cell], sight = e.kind == 'S' || e.kind == 'O' ? 0 : ghost ? 5 : e.kind == 'R' ? 8 : e.kind == 'A' ? 6 : 12;
            int[] d = e.kind == 'D' || e.kind == 'A' && random.Next(2) == 0 || e.kind == 'B' && random.Next(3) == 0 ? Danger() : null;
            var ways = new List<int>(4);
            for (int q = 1; q <= 4; q++)
            {
                int n = Beside(cell, q);
                if (n >= 0 && Open(n, ghost) && (!Home(e, n) || Home(e, cell) || tick > 200 && Shut(e, cell)) && (d == null || d[n] == int.MaxValue)) ways.Add(q);
            }
            if (ways.Count == 0) return 0;
            if (away <= sight && away > 0 && random.Next(10) < 8)
            {
                int best = 0, least = away;
                foreach (int q in ways) { int n = Beside(cell, q); if (field[n] < least) { least = field[n]; best = q; } }
                if (best != 0) return best;
            }
            int back = e.dir == 0 ? 0 : e.dir > 2 ? e.dir - 2 : e.dir + 2;
            if (e.dir != 0 && ways.Contains(e.dir) && random.Next(100) < (e.kind == 'O' ? 35 : 70)) return e.dir;
            if (ways.Count > 1) ways.Remove(back);
            return ways[random.Next(ways.Count)];
        }

        // ── danger, for the enemies, the rival and safe respawns ────────────────────────────────
        /// <summary>For every cell the tick its next flame starts (MaxValue: none known). Chains included.</summary>
        public int[] Danger()
        {
            if (dangerTick == tick) return danger;
            dangerTick = tick;
            Foresee(danger, -1, 0);
            return danger;
        }

        /// <summary>The same with one more bomb that could be placed now at extra.</summary>
        public void Foresee(int[] into, int extra, int range)
        {
            for (int i = 0; i < Cells; i++) into[i] = flameUntil[i] >= tick ? tick : int.MaxValue;
            var all = new List<(int cell, int at, int range)>();
            foreach (var b in bombs) if (!b.gone) all.Add((b.cell, b.at, b.range));
            if (extra >= 0) all.Add((extra, tick + Fuse, range));
            all.Sort((a, b) => a.at.CompareTo(b.at));
            for (bool again = true; again;)
            {
                again = false;
                for (int i = 0; i < all.Count; i++)
                {
                    var b = all[i];
                    if (into[b.cell] < b.at) { b.at = into[b.cell]; all[i] = b; }
                    ray.Clear();
                    Rays(b.cell, b.range, ray);
                    foreach (int c in ray) if (into[c] > b.at) { into[c] = b.at; again |= BombAt(c) != null; }
                }
            }
            foreach (var e in enemies)
                if (e.Alive && e.strikeAt > tick)
                    for (int i = 0; i < Cells; i++) if (Struck(e, i) && into[i] > e.strikeAt) into[i] = e.strikeAt;
        }
    }

    /// <summary>The rival: sees what a player sees (never the hidden gifts) and gives the same inputs. Levels 0-4:
    /// beginner, easy, medium, hard, expert.</summary>
    public sealed class BombAi
    {
        static readonly int[] Reaction = { 13, 10, 7, 4, 2 }, Slip = { 24, 16, 9, 3, 0 };
        static readonly float[] Hunt = { 0, .15f, .4f, .8f, 1.1f };

        readonly BombGame game;
        readonly BombGame.Player me;
        readonly int level;
        readonly Random random;
        readonly int[] dist = new int[BombGame.Cells], from = new int[BombGame.Cells], trial = new int[BombGame.Cells], enemyAway = new int[BombGame.Cells], enemyTime = new int[BombGame.Cells];     // cells and ticks to the nearest enemy
        static readonly int[] Calm = { 0, 15, 40, 65, 90 };       // ticks its hiding place should stay free of enemies
        static readonly int[] Margin = { 0, 0, 4, 9, 14 };
        static readonly int[] Wary = { 0, 2, 3, 5, 6 };        // from how many cells it keeps clear of enemies
        static readonly int[] Room = { 0, 2, 4, 6, 7 };        // enemies this near to its hiding place spoil a bomb plan
        bool ignoreEnemies;
        int nextThink, goal = -1, stepDir;
        bool bombThere;
        int lastBomb;
        /// <summary>No bomb for 5 seconds: it was too careful, so it goes closer to the enemies than it likes.</summary>
        int Careful(int cells) => game.tick - lastBomb > 100 ? Math.Min(cells, 2) : cells;
        readonly List<int> order = new List<int>(), ray = new List<int>();

        public BombAi(BombGame game, int player, int level, int seed)
        {
            this.game = game; me = game.players[player]; this.level = level; random = new Random(seed);
        }

        /// <summary>Sets this tick's inputs. Call before BombGame.Tick.</summary>
        public void Steer()
        {
            if (!me.alive) return;
            int cell = me.Cell;
            bool centred = me.x == cell % BombGame.W * BombGame.Unit && me.y == cell / BombGame.W * BombGame.Unit;
            int[] danger = game.Danger();
            bool unsafeNow = danger[cell] != int.MaxValue && (level > 0 || danger[cell] - game.tick < 34);
            Enemies();
            bool chased = level > 0 && enemyAway[cell] <= Careful(level < 3 ? level : 3);
            if (!centred && stepDir != 0 && !(unsafeNow && level >= 2 && game.tick >= nextThink))
            {
                int next = BombGame.Beside(cell, stepDir);
                if (next < 0 || game.Open(next) && !(chased && enemyAway[next] < enemyAway[cell])) { me.want = stepDir; return; }
            }
            if (game.tick < nextThink && !unsafeNow && !chased && centred && goal < 0) { me.want = 0; return; }
            nextThink = game.tick + Reaction[level];
            Look(cell, danger);
            if (unsafeNow || chased)
            {
                goal = Refuge(danger);
                if (unsafeNow && (goal < 0 || danger[goal] != int.MaxValue))
                {
                    ignoreEnemies = true;       // past an enemy is better than in the flames
                    Look(cell, danger);
                    ignoreEnemies = false;
                    goal = Refuge(danger);
                }
                bombThere = false;
                // Cornered: a bomb between us stops the enemy, and may get it.
                if (!unsafeNow && level >= 2 && game.CanPlace(me) && (goal < 0 || enemyAway[goal] <= 3))
                {
                    ignoreEnemies = true;
                    me.place = Escape(cell);
                    ignoreEnemies = false;
                    if (me.place) { lastBomb = game.tick; nextThink = game.tick + 1; goal = -1; stepDir = 0; me.want = 0; return; }
                }
            }
            else
            {
                if (goal == cell || goal < 0 || dist[goal] == int.MaxValue || random.Next(100) < 25)
                {
                    if (goal == cell && bombThere && game.CanPlace(me) && Escape(cell))
                    {
                        me.place = true;
                        lastBomb = game.tick;
                        goal = -1;
                        bombThere = false;
                        nextThink = game.tick + 1;
                        me.want = 0;
                        stepDir = 0;
                        return;
                    }
                    Pick(cell, danger);
                }
            }
            stepDir = goal >= 0 && goal != cell ? Step(cell) : 0;
            if (stepDir != 0 && !unsafeNow && random.Next(100) < Slip[level]) stepDir = 0;
            if (stepDir != 0 && !unsafeNow)
            {
                int n = BombGame.Beside(cell, stepDir);
                if (n >= 0 && danger[n] != int.MaxValue && level > 0) stepDir = 0;      // wait for the flames
            }
            me.want = stepDir;
            if (stepDir == 0 && !centred)       // finish the step: half in a side lane is half in the way
            {
                int dx = cell % BombGame.W * BombGame.Unit - me.x, dy = cell / BombGame.W * BombGame.Unit - me.y;
                me.want = dx > 0 ? 2 : dx < 0 ? 4 : dy > 0 ? 3 : 1;
            }
            // Goals in this very cell (a bomb to place) are acted on at once.
            if (goal == cell && bombThere) nextThink = game.tick;
        }

        int TicksPerCell => BombGame.Unit / me.Pace + 1;

        /// <summary>Walks outwards from here over cells that can be passed before or after their flames.</summary>
        void Look(int start, int[] danger)
        {
            for (int i = 0; i < dist.Length; i++) dist[i] = int.MaxValue;
            order.Clear();
            order.Add(start);
            dist[start] = 0;
            from[start] = 0;
            for (int k = 0; k < order.Count; k++)
            {
                int c = order[k];
                for (int d = 1; d <= 4; d++)
                {
                    int n = BombGame.Beside(c, d);
                    if (n < 0 || dist[n] != int.MaxValue || !game.Open(n)) continue;
                    int arrive = game.tick + (dist[c] + 1) * TicksPerCell;
                    if (danger[n] != int.MaxValue && arrive + 4 >= danger[n] && arrive <= danger[n] + BombGame.FlameTicks + 2) continue;
                    if (!ignoreEnemies && Reached(n, (dist[c] + 1) * TicksPerCell)) continue;
                    dist[n] = dist[c] + 1;
                    from[n] = d;
                    order.Add(n);
                }
            }
        }

        /// <summary>How many steps, and how many ticks, the nearest enemy is from every cell (near ones only). An enemy
        /// touches from .64 of a cell away.</summary>
        void Enemies()
        {
            for (int i = 0; i < enemyAway.Length; i++) { enemyAway[i] = 99; enemyTime[i] = 9999; }
            var q = new Queue<int>();
            foreach (var e in game.enemies)
            {
                if (!e.Alive) continue;
                int pace = Math.Max(1, BombGame.PaceOf(e.kind)), c = e.Cell;
                bool ghost = e.kind == 'G';
                away.Clear();
                away[c] = 0;
                q.Enqueue(c);
                while (q.Count > 0)
                {
                    c = q.Dequeue();
                    int n = away[c];
                    int ticks = Math.Max(0, Math.Max(Math.Abs(e.x - c % BombGame.W * BombGame.Unit), Math.Abs(e.y - c / BombGame.W * BombGame.Unit)) - 640) / pace;
                    if (n > 1) ticks = Math.Max(ticks, (n * BombGame.Unit - 1140) / pace);
                    if (n < enemyAway[c]) enemyAway[c] = n;
                    if (ticks < enemyTime[c]) enemyTime[c] = ticks;
                    if (n >= 8) continue;
                    for (int d = 1; d <= 4; d++)
                    {
                        int to = BombGame.Beside(c, d);
                        if (to < 0 || away.ContainsKey(to) || !game.Open(to, ghost)) continue;
                        away[to] = n + 1;
                        q.Enqueue(to);
                    }
                }
            }
        }
        readonly Dictionary<int, int> away = new Dictionary<int, int>();

        /// <summary>Could an enemy be there by the time I arrive?</summary>
        bool Reached(int cell, int ticks) => enemyAway[cell] <= Careful(Wary[level]) && enemyTime[cell] <= ticks + Margin[level];

        /// <summary>The nearest place without flames, and away from the enemies.</summary>
        int Refuge(int[] danger)
        {
            int best = -1;
            float value = float.NegativeInfinity;
            foreach (int c in order)
            {
                if (dist[c] > 9) break;
                float v = (danger[c] == int.MaxValue ? 0 : -1000 + (danger[c] - game.tick)) + (level > 0 ? Math.Min(enemyAway[c], 8) * 3 : 0) - dist[c];
                if (v > value) { value = v; best = c; }
            }
            return best;
        }

        int Step(int start)
        {
            int c = goal, dir = 0;
            while (c != start && dist[c] != int.MaxValue) { dir = from[c]; c = BombGame.Beside(c, dir > 2 ? dir - 2 : dir + 2); if (c < 0) return 0; }
            return dir;
        }

        void Pick(int cell, int[] danger)
        {
            goal = -1;
            bombThere = false;
            float best = 0;
            var spots = new List<(float value, int cell)>();
            foreach (int c in order)
            {
                if (danger[c] != int.MaxValue || level > 1 && enemyAway[c] <= 1) continue;
                float far = 1f + dist[c] * .35f;
                var item = game.items[c];
                if (item != BombItem.None && level > 0)
                {
                    float v = (BombGame.PointsOf(item) + (item >= BombItem.ExtraBomb ? 35 : 5)) / far;
                    if (v > best) { best = v; goal = c; bombThere = false; }
                }
                if (dist[c] > (level < 2 ? 5 : 9) || me.live >= me.bombs) continue;
                float value = Worth(c);
                if (value > 0) spots.Add((value / far * (level == 0 ? .5f + (float)random.NextDouble() : 1f), c));
            }
            spots.Sort((a, b) => b.value.CompareTo(a.value));
            for (int i = 0; i < spots.Count && i < 5; i++)
            {
                if (spots[i].value <= best) break;
                if (!Escape(spots[i].cell)) continue;
                best = spots[i].value;
                goal = spots[i].cell;
                bombThere = true;
            }
            if (goal < 0 && order.Count > 1 && random.Next(100) < 40)
            {
                int c = order[random.Next(Math.Min(order.Count, 12))];
                if (danger[c] == int.MaxValue) goal = c;
            }
        }

        /// <summary>What a bomb here would bring: bricks, enemies and the other player in its rays.</summary>
        float Worth(int cell)
        {
            ray.Clear();
            game.Rays(cell, me.range, ray);
            float value = 0;
            foreach (int c in ray)
            {
                if (game.grid[c] == BombGame.Brick) value += 17;
                foreach (var e in game.enemies) if (e.Alive && e.Cell == c) value += 12 + BombGame.PointsOf(e.kind) * (level < 2 ? .2f : .45f) / e.hp;
                foreach (var p in game.players) if (p != me && p.alive && p.Cell == c && game.tick >= p.safeUntil) value += 100 * Hunt[level];
            }
            if (game.EnemiesLeft <= 3 && level >= 2)
                foreach (var e in game.enemies)
                    if (e.Alive) value += Math.Max(0, 8 - Math.Abs(e.Cell % BombGame.W - cell % BombGame.W) - Math.Abs(e.Cell / BombGame.W - cell / BombGame.W)) * 1.5f;
            return value;
        }

        /// <summary>Is there a safe cell to reach in time after placing a bomb there?</summary>
        bool Escape(int cell)
        {
            game.Foresee(trial, cell, me.range);
            var seen = new Dictionary<int, int> { [cell] = 0 };
            var list = new List<int> { cell };
            for (int k = 0; k < list.Count; k++)
            {
                int c = list[k], n = seen[c];
                if (trial[c] == int.MaxValue && (ignoreEnemies || enemyAway[c] >= Careful(Room[level]) && enemyTime[c] >= Calm[level] - (game.tick - lastBomb) / 5)) return true;
                for (int d = 1; d <= 4; d++)
                {
                    int q = BombGame.Beside(c, d);
                    if (q < 0 || seen.ContainsKey(q) || !game.Open(q) || !ignoreEnemies && Reached(q, (n + 1) * TicksPerCell)) continue;
                    int arrive = game.tick + (n + 1) * TicksPerCell;
                    if (trial[q] != int.MaxValue && arrive + (level == 0 ? 0 : 7) >= trial[q]) continue;
                    seen[q] = n + 1;
                    list.Add(q);
                }
            }
            return false;
        }
    }
}

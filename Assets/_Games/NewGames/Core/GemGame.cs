using System;
using System.Collections.Generic;

namespace GamesPanda.MiniGames
{
    /// <summary>One step of a move, for the screen to show: what went, what was made, and the board after everything fell.</summary>
    public sealed class GemWave
    {
        public readonly List<int> gone = new List<int>();               // cells whose gem was cleared
        public readonly List<int> hit = new List<int>();                // cells whose ground was hit
        public readonly List<(int cell, byte special)> fired = new List<(int, byte)>(), made = new List<(int, byte)>();
        public readonly List<int> targets = new List<int>();            // where a lightning or a butterfly went
        public int points;
        public int[] ids; public byte[] gem, special; public char[] ground; public byte[] hp;       // after the fall
    }

    /// <summary>
    /// One player's board of Gem Battle 3D (owner's specification v1.0, 25 Dec 2026): the same seed gives both players the same
    /// 30 battlefields in the same order and the same stream of new gems. Everything follows from the seed and the swaps.
    /// </summary>
    public sealed class GemBoard
    {
        public const int Size = 8, Cells = 64, None = 255, Neutral = 6;
        public const string Letters = "BGRYOP";
        public const byte Plain = 0, RocketH = 1, RocketV = 2, Rainbow = 3, Lightning = 4, Bomb = 5, Butterfly = 6;
        const string Overlays = "ILGK", Solids = "WHTC";
        const int MostWaves = 20;

        public readonly int[] order = new int[30];
        public readonly byte[] gem = new byte[Cells], special = new byte[Cells], hp = new byte[Cells];
        public readonly char[] ground = new char[Cells];
        public readonly bool[] spawned = new bool[Cells];       // chocolate that grew: no goal, no points
        public readonly int[] ids = new int[Cells];
        public int stage, score, stageScore, boards, goalsDone, gemsGone, moves;
        public GemMap map;
        public int[] need, have;
        public bool Done => stage >= order.Length;
        /// <summary>The gems were mixed anew at the end of the last move; the board was finished by it.</summary>
        public bool shuffled, cleared;
        /// <summary>Every step of the last move, if asked for.</summary>
        public List<GemWave> waves;
        public int waveCount;

        readonly ulong seed;
        Dice refill, mixer;
        int nextId, chocolate;
        // of the wave being worked out
        readonly bool[] going = new bool[Cells], natural = new bool[Cells], struck = new bool[Cells], firedAt = new bool[Cells];
        readonly Queue<int> queue = new Queue<int>();
        readonly List<(int cell, byte kind, byte color)> blasts = new List<(int, byte, byte)>();
        int groundPoints;
        bool chocolateHit;
        GemWave wave;

        public GemBoard(ulong seed)
        {
            this.seed = seed;
            for (int i = 0; i < 30; i++) order[i] = i;
            var d = new Dice(Dice.Mix(seed, 101));
            d.Shuffle(order);
            Load();
        }

        GemBoard(GemBoard o, Dice planning)
        {
            seed = o.seed; order = o.order;
            Array.Copy(o.gem, gem, Cells); Array.Copy(o.special, special, Cells); Array.Copy(o.hp, hp, Cells); Array.Copy(o.ground, ground, Cells);
            Array.Copy(o.spawned, spawned, Cells); Array.Copy(o.ids, ids, Cells);
            stage = o.stage; score = o.score; stageScore = o.stageScore; boards = o.boards; goalsDone = o.goalsDone; gemsGone = o.gemsGone; moves = o.moves;
            map = o.map; need = o.need; have = (int[])o.have.Clone();
            nextId = o.nextId; chocolate = o.chocolate;
            refill = mixer = planning;
        }

        /// <summary>A copy to plan with: its new gems come from the planner's own dice, not from the ones that will really fall.</summary>
        public GemBoard Imagine(Dice planning) => new GemBoard(this, planning);

        void Load()
        {
            if (Done) return;
            map = GemMap.All[order[stage]];
            ulong s = Dice.Mix(seed, (ulong)(200 + stage));
            refill = new Dice(Dice.Mix(s, 1)); mixer = new Dice(Dice.Mix(s, 2));
            stageScore = 0;
            need = new int[map.goals.Length]; have = new int[map.goals.Length];
            for (int i = 0; i < need.Length; i++) need[i] = int.Parse(map.goals[i].Substring(1));
            chocolate = 0;
            for (int c = 0; c < Cells; c++)
            {
                ground[c] = map.ground[c];
                gem[c] = map.gems[c] == '.' ? (byte)None : (byte)Letters.IndexOf(map.gems[c]);
                special[c] = Plain; spawned[c] = false;
                hp[c] = (byte)(ground[c] == 'H' || ground[c] == 'T' ? 2 : Solid(c) ? 1 : 0);
                ids[c] = gem[c] == None ? 0 : ++nextId;
                if (ground[c] == 'C') chocolate++;
            }
        }

        // ── the cells ───────────────────────────────────────────────────────────────────────────
        public bool Solid(int c) => Solids.IndexOf(ground[c]) >= 0;
        public bool Anchored(int c) => ground[c] == 'I' || ground[c] == 'L';
        /// <summary>Nothing can lie here: a hole, a stone, a box.</summary>
        public bool Blocked(int c) => ground[c] == '#' || ground[c] == '-' || Solid(c);
        public bool Movable(int c) => gem[c] != None && !Anchored(c);
        static bool Core(int c) => c / Size >= 2 && c / Size <= 5 && c % Size >= 2 && c % Size <= 5;
        public static bool Next(int a, int b) => a >= 0 && b >= 0 && a < Cells && b < Cells && (Math.Abs(a - b) == Size || Math.Abs(a - b) == 1 && a / Size == b / Size);

        int Goal(int c)     // the goal that this cell's ground belongs to and that still misses some
        {
            if (spawned[c]) return -1;
            for (int i = 0; i < need.Length; i++) if (map.goals[i][0] == ground[c] && have[i] < need[i]) return i;
            return -1;
        }
        bool WantsColor(int color)
        {
            if (color > 5) return false;
            for (int i = 0; i < need.Length; i++) if (map.goals[i][0] == char.ToLowerInvariant(Letters[color]) && have[i] < need[i]) return true;
            return false;
        }
        void Count(char what, int n)
        {
            for (int i = 0; i < need.Length; i++)
            {
                if (map.goals[i][0] != what || have[i] >= need[i]) continue;
                have[i] = Math.Min(need[i], have[i] + n);
                if (have[i] >= need[i]) goalsDone++;
            }
        }

        // ── swaps ───────────────────────────────────────────────────────────────────────────────
        public bool Legal(int a, int b)
        {
            if (Done || !Next(a, b) || !Movable(a) || !Movable(b)) return false;
            if (special[a] == Rainbow || special[b] == Rainbow || special[a] != Plain && special[b] != Plain) return true;
            if (gem[a] == gem[b]) return false;
            Flip(a, b);
            bool fits = Matches(a) || Matches(b);
            Flip(a, b);
            return fits;
        }

        void Flip(int a, int b)
        {
            (gem[a], gem[b]) = (gem[b], gem[a]); (special[a], special[b]) = (special[b], special[a]); (ids[a], ids[b]) = (ids[b], ids[a]);
        }

        bool Same(int r, int c, int color) => r >= 0 && c >= 0 && r < Size && c < Size && gem[r * Size + c] == color;
        bool Matches(int cell)
        {
            int k = gem[cell], r = cell / Size, c = cell % Size;
            if (k > 5) return false;
            int n = 1, m = 1;
            for (int i = 1; Same(r, c - i, k); i++) n++;
            for (int i = 1; Same(r, c + i, k); i++) n++;
            for (int i = 1; Same(r - i, c, k); i++) m++;
            for (int i = 1; Same(r + i, c, k); i++) m++;
            if (n >= 3 || m >= 3) return true;
            for (int y = -1; y <= 0; y++) for (int x = -1; x <= 0; x++) if (Same(r + y, c + x, k) && Same(r + y, c + x + 1, k) && Same(r + y + 1, c + x, k) && Same(r + y + 1, c + x + 1, k)) return true;
            return false;
        }

        public bool AnyLegal()
        {
            for (int c = 0; c < Cells; c++) if (c % Size < 7 && Legal(c, c + 1) || c < 56 && Legal(c, c + Size)) return true;
            return false;
        }

        /// <summary>How long the last move holds this board (specification: swap 0.12 s, each wave 0.18 s, 0.1 s of rest).</summary>
        public float Seconds => Math.Max(.35f, .22f + .18f * waveCount) + (cleared ? .65f : 0);

        /// <summary>Makes the swap from a to b with everything that follows; false (and nothing changed) if it is not allowed.</summary>
        public bool Swap(int a, int b, bool watch = false)
        {
            if (!Legal(a, b)) return false;
            waves = watch ? new List<GemWave>() : null;
            waveCount = 0; shuffled = cleared = false; chocolateHit = false;
            moves++;
            bool pair = special[a] == Rainbow || special[b] == Rainbow || special[a] != Plain && special[b] != Plain;
            Flip(a, b);
            for (int w = 0; w < MostWaves; w++)
            {
                Clean();
                int points = 0;
                if (w == 0 && pair) Pair(a, b); else if (!Natural(w == 0 ? a : -1, w == 0 ? b : -1, ref points)) break;
                Blast();
                int extra = 0;
                for (int c = 0; c < Cells; c++) if (going[c] && gem[c] != None && !natural[c]) extra++;
                points = (points + extra * 10) * Math.Min(5, w + 2) / 2;
                Take();
                points += groundPoints;
                score += points; stageScore += points;
                Count('s', points);
                Fall();
                waveCount++;
                if (wave == null) continue;
                wave.points = points;
                wave.ids = (int[])ids.Clone(); wave.gem = (byte[])gem.Clone(); wave.special = (byte[])special.Clone(); wave.ground = (char[])ground.Clone(); wave.hp = (byte[])hp.Clone();
                waves.Add(wave);
            }
            if (HasMatch()) Mix();      // twenty waves and still going: settled without points
            if (All())
            {
                cleared = true;
                boards++;
                score += 500;
                stage++;
                if (!Done) Load();
                return true;
            }
            Grow();
            if (!AnyLegal()) Mix();
            return true;
        }

        bool All() { for (int i = 0; i < need.Length; i++) if (have[i] < need[i]) return false; return true; }

        void Clean()
        {
            Array.Clear(going, 0, Cells); Array.Clear(natural, 0, Cells); Array.Clear(struck, 0, Cells); Array.Clear(firedAt, 0, Cells);
            queue.Clear(); blasts.Clear();
            groundPoints = 0;
            wave = waves != null ? new GemWave() : null;
        }

        // ── natural matches ─────────────────────────────────────────────────────────────────────
        struct Pattern { public int first, step, count; public bool square; }
        readonly List<Pattern> patterns = new List<Pattern>();
        readonly int[] owner = new int[Cells];
        int[] root = new int[64];
        int Root(int i) { while (root[i] != i) i = root[i]; return i; }

        void Scan()
        {
            patterns.Clear();
            for (int r = 0; r < Size; r++) for (int k = 0; k < 2; k++)
                for (int i = 0; i < Size;)
                {
                    int At(int j) => k == 0 ? r * Size + j : j * Size + r;
                    int color = gem[At(i)], n = 1;
                    while (i + n < Size && gem[At(i + n)] == color) n++;
                    if (color < 6 && n >= 3) patterns.Add(new Pattern { first = At(i), step = k == 0 ? 1 : Size, count = n });
                    i += n;
                }
            for (int c = 0; c < Cells - Size; c++)
                if (c % Size < 7 && gem[c] < 6 && gem[c] == gem[c + 1] && gem[c] == gem[c + Size] && gem[c] == gem[c + Size + 1]) patterns.Add(new Pattern { first = c, square = true, count = 4 });
        }

        static int CellOf(Pattern p, int i) => p.square ? p.first + (i & 1) + (i >> 1) * Size : p.first + i * p.step;
        bool HasMatch() { Scan(); return patterns.Count > 0; }

        // Groups of patterns that share a cell; each makes one special at most and clears the rest.
        bool Natural(int from, int to, ref int points)
        {
            Scan();
            if (patterns.Count == 0) return false;
            if (root.Length < patterns.Count) root = new int[patterns.Count * 2];
            for (int i = 0; i < patterns.Count; i++) root[i] = i;
            for (int c = 0; c < Cells; c++) owner[c] = -1;
            for (int i = 0; i < patterns.Count; i++)
                for (int j = 0; j < patterns[i].count; j++)
                {
                    int c = CellOf(patterns[i], j);
                    if (owner[c] < 0) owner[c] = i; else root[Root(i)] = Root(owner[c]);
                }
            var kept = new List<(int cell, byte special)>();
            for (int first = 0; first < Cells; first++)     // by the group's smallest cell
            {
                if (owner[first] < 0 || natural[first]) continue;
                int g = Root(owner[first]), size = 0, longest = 0, step = 0;
                bool level = false, upright = false, hasSpecial = false, holdsFrom = false, holdsTo = false;
                for (int i = 0; i < patterns.Count; i++)
                {
                    if (Root(i) != g || patterns[i].square) continue;
                    if (patterns[i].step == 1) level = true; else upright = true;
                    if (patterns[i].count > longest) { longest = patterns[i].count; step = patterns[i].step; }
                }
                int spare = -1;
                for (int c = first; c < Cells; c++)
                {
                    if (owner[c] < 0 || Root(owner[c]) != g) continue;
                    size++;
                    natural[c] = true;
                    if (special[c] != Plain) hasSpecial = true;
                    else if (!Anchored(c)) { if (spare < 0) spare = c; if (c == from) holdsFrom = true; if (c == to) holdsTo = true; }
                }
                bool cross = level && upright && Crossing(g);
                byte kind = cross ? Bomb : longest >= 6 ? Lightning : longest == 5 ? Rainbow : longest == 4 ? (step == 1 ? RocketH : RocketV) : longest == 3 && !Square(g) ? Plain : Butterfly;
                points += cross ? 150 + 10 * (size - 5) : longest >= 6 ? 100 + 10 * (size - 5) : longest == 5 ? 100 : kind == Plain ? 30 : 50;
                int keep = kind == Plain || hasSpecial ? -1 : holdsTo ? to : holdsFrom ? from : spare;
                for (int c = first; c < Cells; c++)
                {
                    if (owner[c] < 0 || Root(owner[c]) != g) continue;
                    Beside(c);
                    if (c != keep) Clear(c);
                }
                if (keep >= 0) kept.Add((keep, kind));
            }
            foreach (var (cell, kind) in kept)
            {
                special[cell] = kind;
                if (kind == Rainbow) gem[cell] = Neutral;
                wave?.made.Add((cell, kind));
            }
            return true;
        }

        bool Square(int g) { for (int i = 0; i < patterns.Count; i++) if (patterns[i].square && Root(i) == g) return true; return false; }
        bool Crossing(int g)
        {
            for (int i = 0; i < patterns.Count; i++)
            {
                if (patterns[i].square || patterns[i].step != 1 || Root(i) != g) continue;
                for (int j = 0; j < patterns.Count; j++)
                {
                    if (patterns[j].square || patterns[j].step == 1 || Root(j) != g) continue;
                    int r = patterns[i].first / Size, c = patterns[j].first % Size, c0 = patterns[i].first % Size, r0 = patterns[j].first / Size;
                    if (c >= c0 && c < c0 + patterns[i].count && r >= r0 && r < r0 + patterns[j].count) return true;
                }
            }
            return false;
        }

        void Beside(int c)
        {
            if (c % Size > 0) HitSolid(c - 1);
            if (c % Size < 7) HitSolid(c + 1);
            if (c >= Size) HitSolid(c - Size);
            if (c < 56) HitSolid(c + Size);
        }

        // ── blasts ──────────────────────────────────────────────────────────────────────────────
        void Clear(int c)
        {
            if (gem[c] == None || going[c]) return;
            going[c] = true;
            if (special[c] != Plain) queue.Enqueue(c);
        }

        void HitSolid(int c)
        {
            if (!Solid(c) || struck[c]) return;
            struck[c] = true;
        }

        void Hit(int c) { if (Solid(c)) HitSolid(c); else Clear(c); }
        void Row(int r) { if (r >= 0 && r < Size) for (int c = 0; c < Size; c++) Hit(r * Size + c); }
        void Column(int c) { if (c >= 0 && c < Size) for (int r = 0; r < Size; r++) Hit(r * Size + c); }
        void Around(int cell, int reach)
        {
            int r = cell / Size, c = cell % Size;
            for (int y = Math.Max(0, r - reach); y <= Math.Min(7, r + reach); y++) for (int x = Math.Max(0, c - reach); x <= Math.Min(7, c + reach); x++) Hit(y * Size + x);
        }

        void Fire(int cell, byte kind)
        {
            if (kind != Plain) wave?.fired.Add((cell, kind));
            switch (kind)
            {
                case RocketH: Row(cell / Size); break;
                case RocketV: Column(cell % Size); break;
                case Bomb: Around(cell, 1); break;
                case Lightning: Aim(cell, 5); break;
                case Butterfly: Aim(cell, 1); break;
                case Rainbow:
                    var count = new int[6];
                    int best = 0;
                    for (int c = 0; c < Cells; c++) if (gem[c] < 6) count[gem[c]]++;
                    for (int k = 1; k < 6; k++) if (count[k] > count[best]) best = k;
                    for (int c = 0; c < Cells; c++) if (gem[c] == best) Clear(c);
                    break;
            }
        }

        void Aim(int origin, int shots)
        {
            for (int s = 0; s < shots; s++)
            {
                int at = -1, rank = 9;
                for (int c = 0; c < Cells; c++)
                {
                    if (c == origin || going[c] || struck[c] || gem[c] == None && !Solid(c)) continue;
                    int k = Goal(c) >= 0 ? 0 : gem[c] != None && WantsColor(gem[c]) ? 1 : 2;
                    if (k < rank) { rank = k; at = c; }
                }
                if (at < 0) return;
                wave?.targets.Add(at);
                Hit(at);
            }
        }

        void Pair(int from, int to)
        {
            byte a = special[to], b = special[from];        // after the swap: a is the one that was moved
            int ca = gem[to], cb = gem[from];
            firedAt[from] = firedAt[to] = true;
            going[from] = going[to] = true;
            bool ra = a == RocketH || a == RocketV, rb = b == RocketH || b == RocketV;
            if (a == Rainbow && b == Rainbow) { wave?.fired.Add((to, Rainbow)); for (int c = 0; c < Cells; c++) Hit(c); }
            else if (a == Rainbow || b == Rainbow)
            {
                byte other = a == Rainbow ? b : a;
                int color = a == Rainbow ? cb : ca;
                wave?.fired.Add((a == Rainbow ? to : from, Rainbow));
                if (other != Plain) { firedAt[from] = firedAt[to] = false; firedAt[a == Rainbow ? to : from] = true; queue.Enqueue(a == Rainbow ? from : to); }
                for (int c = 0; c < Cells; c++)
                {
                    if (gem[c] != color || going[c]) continue;
                    if (other != Plain) special[c] = other;
                    Clear(c);
                }
            }
            else if (ra && rb) { wave?.fired.Add((to, RocketH)); wave?.fired.Add((to, RocketV)); Row(to / Size); Column(to % Size); }
            else if (a == Bomb && b == Bomb) { wave?.fired.Add((to, Bomb)); Around(to, 2); }
            else if (ra && b == Bomb || rb && a == Bomb)
            {
                wave?.fired.Add((to, Bomb));
                for (int i = -1; i <= 1; i++)
                {
                    if (to / Size + i >= 0 && to / Size + i < Size) wave?.fired.Add(((to / Size + i) * Size + to % Size, RocketH));
                    if (to % Size + i >= 0 && to % Size + i < Size) wave?.fired.Add((to / Size * Size + to % Size + i, RocketV));
                    Row(to / Size + i); Column(to % Size + i);
                }
            }
            else if (a <= b) { Fire(to, a); Fire(from, b); }
            else { Fire(from, b); Fire(to, a); }
        }

        void Blast()
        {
            while (queue.Count > 0)
            {
                int c = queue.Dequeue();
                if (firedAt[c]) continue;
                firedAt[c] = true;
                Fire(c, special[c]);
            }
        }

        // ── after the blasts ────────────────────────────────────────────────────────────────────
        void Take()
        {
            for (int c = 0; c < Cells; c++)
            {
                if (struck[c])
                {
                    wave?.hit.Add(c);
                    if (ground[c] == 'C') chocolateHit = true;
                    if (--hp[c] > 0) continue;
                    char was = ground[c];
                    if (!spawned[c]) { groundPoints += was == 'H' ? 100 : was == 'T' ? 200 : 50; Count(was, 1); }
                    ground[c] = '.';
                    spawned[c] = false;
                }
                if (!going[c] || gem[c] == None) continue;
                wave?.gone.Add(c);
                if (gem[c] < 6) Count(char.ToLowerInvariant(Letters[gem[c]]), 1);
                gemsGone++;
                gem[c] = None; special[c] = Plain; ids[c] = 0;
                if (Overlays.IndexOf(ground[c]) < 0) continue;
                wave?.hit.Add(c);
                groundPoints += 50;
                Count(ground[c], 1);
                ground[c] = '.';
            }
        }

        void Fall()
        {
            for (int x = 0; x < Size; x++)
                for (int bottom = 7; bottom >= 0;)
                {
                    int c = bottom * Size + x;
                    if (Blocked(c) || Anchored(c)) { bottom--; continue; }
                    int top = bottom;
                    while (top > 0 && !Blocked((top - 1) * Size + x) && !Anchored((top - 1) * Size + x)) top--;
                    int to = bottom;
                    for (int y = bottom; y >= top; y--)
                    {
                        int from = y * Size + x;
                        if (gem[from] == None) continue;
                        if (to != y) { int t = to * Size + x; gem[t] = gem[from]; special[t] = special[from]; ids[t] = ids[from]; gem[from] = None; special[from] = Plain; ids[from] = 0; }
                        to--;
                    }
                    for (; to >= top; to--) { int t = to * Size + x; gem[t] = (byte)refill.Below(6); special[t] = Plain; ids[t] = ++nextId; }
                    bottom = top - 1;
                }
        }

        void Grow()
        {
            if (chocolate == 0 || chocolateHit) return;
            int now = 0;
            for (int c = 0; c < Cells; c++) if (ground[c] == 'C') now++;
            if (now == 0 || now >= chocolate + 4) return;
            for (int c = 0; c < Cells; c++)
            {
                if (ground[c] != '.' || Core(c) || gem[c] == None || special[c] != Plain) continue;
                bool beside = c % Size > 0 && ground[c - 1] == 'C' || c % Size < 7 && ground[c + 1] == 'C' || c >= Size && ground[c - Size] == 'C' || c < 56 && ground[c + Size] == 'C';
                if (!beside) continue;
                ground[c] = 'C'; hp[c] = 1; spawned[c] = true;
                gem[c] = None; ids[c] = 0;
                return;
            }
        }

        // No move left (or no end to the matches): the plain gems change places until there is a move and no match.
        void Mix()
        {
            shuffled = true;
            var at = new List<int>();
            for (int c = 0; c < Cells; c++) if (Movable(c) && special[c] == Plain) at.Add(c);
            var colors = new List<byte>();
            for (int t = 0; t < 400; t++)
            {
                colors.Clear();
                foreach (int c in at) colors.Add(t < 64 ? gem[c] : (byte)mixer.Below(6));
                mixer.Shuffle(colors);
                for (int i = 0; i < at.Count; i++) gem[at[i]] = colors[i];
                // Most random boards hold a match somewhere: the gems of one are changed one by one.
                for (int k = 0; k < 60 && HasMatch(); k++)
                {
                    int c = CellOf(patterns[0], mixer.Below(patterns[0].count)), o = at[mixer.Below(at.Count)];
                    if (!at.Contains(c)) continue;
                    if (t < 64) (gem[c], gem[o]) = (gem[o], gem[c]); else gem[c] = (byte)mixer.Below(6);
                }
                if (!HasMatch() && AnyLegal()) return;
            }
        }

        /// <summary>Who is ahead: points, then finished battlefields, goals, gems. More is better.</summary>
        public int CompareTo(GemBoard o)
        {
            int c = score.CompareTo(o.score);
            if (c == 0) c = boards.CompareTo(o.boards);
            if (c == 0) c = goalsDone.CompareTo(o.goalsDone);
            return c != 0 ? c : gemsGone.CompareTo(o.gemsGone);
        }
    }

    /// <summary>The AI rival: it tries the swaps on copies whose new gems are its own guesses. Think is called every frame.</summary>
    public sealed class GemAi
    {
        public static readonly string[] Levels = { "Beginner", "Easy", "Medium", "Hard", "Expert" };
        static readonly float[] Fastest = { 1.2f, .85f, .6f, .4f, .3f }, Slowest = { 1.8f, 1.3f, .95f, .7f, .55f };
        readonly int level;
        readonly Dice dice;
        readonly List<(int a, int b, float worth)> tried = new List<(int, int, float)>();
        GemBoard board;
        int at, deep;

        public GemAi(int level, ulong seed) { this.level = level; dice = new Dice(seed); }
        public float Delay() => Fastest[level] + (Slowest[level] - Fastest[level]) * dice.Unit();
        public void Start(GemBoard on) { board = on; at = 0; deep = 0; tried.Clear(); }

        /// <summary>Works for a while (steps swaps looked at); true once it has decided.</summary>
        public bool Think(int steps, out int a, out int b)
        {
            a = b = -1;
            for (; at < 128 && steps > 0; at++)
            {
                int c = at / 2, d = at % 2 == 0 ? c + 1 : c + GemBoard.Size;
                if (!board.Legal(c, d)) continue;
                steps--;
                tried.Add((c, d, Worth(c, d)));
            }
            if (at < 128) return false;
            if (tried.Count == 0) return true;
            if (deep == 0) tried.Sort((x, y) => y.worth.CompareTo(x.worth));
            if (level == 0 && dice.Unit() < .55f) { var r = tried[dice.Below(tried.Count)]; a = r.a; b = r.b; return true; }
            if (level == 1 && tried.Count > 3 && dice.Unit() < .4f) { var r = tried[dice.Below(4)]; a = r.a; b = r.b; return true; }
            // The best ones once more, with the best that could follow.
            for (int most = level == 4 ? 5 : 0; deep < Math.Min(most, tried.Count); deep++)
            {
                if (steps <= 0) return false;
                steps -= 12;
                var t = tried[deep];
                var after = board.Imagine(dice);
                after.Swap(t.a, t.b);
                float best = 0;
                if (after.stage == board.stage)
                    for (int c = 0; c < 64; c++) for (int k = 0; k < 2; k++)
                    {
                        int d = k == 0 ? c + 1 : c + GemBoard.Size;
                        if (after.Legal(c, d)) best = Math.Max(best, Gain(after, after.Imagine(dice), c, d));
                    }
                tried[deep] = (t.a, t.b, t.worth + best * .5f);
            }
            int top = 0;
            for (int i = 1; i < tried.Count; i++) if (tried[i].worth > tried[top].worth) top = i;
            a = tried[top].a; b = tried[top].b;
            return true;
        }

        float Worth(int a, int b)
        {
            int looks = level >= 3 ? 2 : 1;
            float sum = 0;
            for (int i = 0; i < looks; i++) sum += Gain(board, board.Imagine(dice), a, b);
            return sum / looks;
        }

        float Gain(GemBoard was, GemBoard now, int a, int b)
        {
            int first = 0;
            foreach (int h in now.have) first += h;
            now.Swap(a, b);
            float w = now.score - was.score;
            if (now.stage != was.stage) return w + 400;
            if (level > 0)
            {
                for (int i = 0; i < now.need.Length; i++) if (was.map.goals[i][0] != 's') w += (now.have[i] - was.have[i]) * (level > 1 ? 420f : 120f) / now.need[i];
            }
            if (level > 1) for (int c = 0; c < 64; c++) if (now.special[c] != GemBoard.Plain) w += now.special[c] == GemBoard.Rainbow ? 90 : now.special[c] == GemBoard.Bomb ? 60 : 35;
            if (level == 0) w = Math.Min(w, 60) + dice.Unit() * 60;
            return w;
        }
    }
}

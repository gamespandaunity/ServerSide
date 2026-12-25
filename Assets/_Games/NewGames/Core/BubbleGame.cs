using System;
using System.Collections.Generic;

namespace GamesPanda.MiniGames
{
    /// <summary>
    /// Rules of Bubble Shooter Battle 3D (owner's specification v1.0, sections 2 and 6) in plain C#. One
    /// <see cref="BubbleMatch"/> has one shuffled order of the 20 battlefields; each player has a <see cref="BubbleBoard"/>
    /// that walks through it at their own speed. Coordinates are in bubble diameters: x 0.5..10.5, y down from the ceiling.
    /// </summary>
    public sealed class BubbleMatch
    {
        public const float Seconds = 600f;
        public readonly int seed;
        public readonly int[] order = new int[20];

        public BubbleMatch(int seed)
        {
            this.seed = seed;
            for (int i = 0; i < 20; i++) order[i] = i;
            var random = new Random(seed);
            for (int i = 19; i > 0; i--) { int j = random.Next(i + 1); (order[i], order[j]) = (order[j], order[i]); }
        }

        /// <summary>1 player a won, -1 b won, 0 draw: score, boards, targets, then accuracy.</summary>
        public static int Compare(BubbleBoard a, BubbleBoard b)
        {
            if (a.score != b.score) return Math.Sign(a.score - b.score);
            if (a.cleared != b.cleared) return Math.Sign(a.cleared - b.cleared);
            if (a.destroyed != b.destroyed) return Math.Sign(a.destroyed - b.destroyed);
            return Math.Sign((long)a.goodShots * Math.Max(1, b.shots) - (long)b.goodShots * Math.Max(1, a.shots));
        }
    }

    public struct Bubble
    {
        public const int Empty = -1, Wild = 6;
        public int color;           // 0..5 = B G R Y O P, 6 = wildcard, -1 = no bubble
        public char special;        // D L Q M W, or 0
        public bool frozen, target;
    }

    public sealed class BubbleShot
    {
        public readonly List<float> px = new List<float>(), py = new List<float>();     // the path, corner by corner
        public float seconds;
        public int row = -1, col = -1, color;
        public bool lands => row >= 0;
        // after Land()
        public readonly List<int> popped = new List<int>(), dropped = new List<int>(), thawed = new List<int>();     // row * 11 + col
        public int points, streakBonus, credited;
        public bool cleared, failed, rainbowEarned;
    }

    public sealed class BubbleBoard
    {
        public const int Rows = 14, Cols = 11, DangerRow = 13;
        public const float RowHeight = 0.8660254f, ShooterX = 5.5f, ShooterY = 14.5f, Speed = 16f;
        // The specification's contact distance is one diameter; a touch less lets a bubble slip through a one-bubble gap.
        const float Contact = .9f;
        const int MaxBounces = 8, MaxAngle = 750;

        public readonly BubbleMatch match;
        public readonly Bubble[] cells = new Bubble[Rows * Cols];
        public int stage, attempt, score, cleared, destroyed, shots, goodShots, streak;
        public bool Done => stage >= 20;
        public int Map => match.order[Math.Min(stage, 19)];
        public bool swapped;

        readonly HashSet<int> credited = new HashSet<int>();        // targets of this stage already paid
        int[] palette;                                              // the stage's colours, in B G R Y O P order
        int nextRaw, creditedHere, tokens;
        readonly List<int> queue = new List<int>();                 // raw index, or -1 for an earned rainbow

        public BubbleBoard(BubbleMatch match) { this.match = match; Load(false); }
        BubbleBoard(BubbleBoard o)
        {
            match = o.match;
            Array.Copy(o.cells, cells, cells.Length);
            stage = o.stage; attempt = o.attempt; score = o.score; cleared = o.cleared; destroyed = o.destroyed; shots = o.shots;
            goodShots = o.goodShots; streak = o.streak; swapped = o.swapped; palette = o.palette; nextRaw = o.nextRaw;
            creditedHere = o.creditedHere; tokens = o.tokens;
            credited = new HashSet<int>(o.credited);
            queue.AddRange(o.queue);
        }
        public BubbleBoard Copy() => new BubbleBoard(this);

        // ── the board ───────────────────────────────────────────────────────────────────────────
        public static int Width(int row) => (row & 1) == 0 ? 11 : 10;
        public static float X(int row, int col) => col + .5f + (row & 1) * .5f;
        public static float Y(int row) => row * RowHeight;
        static bool Valid(int row, int col) => row >= 0 && row < Rows && col >= 0 && col < Width(row);

        static readonly int[][] Neighbours = MakeNeighbours();
        static int[][] MakeNeighbours()
        {
            var all = new int[Rows * Cols][];
            for (int r = 0; r < Rows; r++)
                for (int c = 0; c < Cols; c++)
                {
                    var list = new List<int>(6);
                    int o = (r & 1) == 0 ? -1 : 0;
                    void Add(int rr, int cc) { if (Valid(r, c) && Valid(rr, cc)) list.Add(rr * Cols + cc); }
                    Add(r - 1, c + o); Add(r - 1, c + o + 1); Add(r, c - 1); Add(r, c + 1); Add(r + 1, c + o); Add(r + 1, c + o + 1);
                    all[r * Cols + c] = list.ToArray();
                }
            return all;
        }

        bool Has(int i) => cells[i].color != Bubble.Empty;

        /// <summary>Loads the stage's map; a retry is the same map with the same bubbles to shoot, the score stays.</summary>
        void Load(bool retry)
        {
            for (int i = 0; i < cells.Length; i++) cells[i] = new Bubble { color = Bubble.Empty };
            queue.Clear();
            nextRaw = 0;
            streak = 0;
            swapped = false;
            if (retry) attempt++; else { attempt = 0; credited.Clear(); creditedHere = 0; tokens = 0; }
            if (Done) return;
            var used = new bool[6];
            string[] rows = BubbleMaps.Rows[Map];
            for (int r = 0; r < rows.Length; r++)
                for (int c = 0; c < rows[r].Length; c++)
                {
                    char k = rows[r][c];
                    if (k == '.') continue;
                    var b = new Bubble { target = true, color = "BGRYOP".IndexOf(char.ToUpperInvariant(k)) };
                    if (b.color >= 0) b.frozen = char.IsLower(k);
                    else { b.special = k; b.color = k == 'D' ? 2 : k == 'L' ? 0 : k == 'Q' ? 3 : k == 'M' ? 5 : Bubble.Wild; }
                    if (b.color < 6) used[b.color] = true;
                    cells[r * Cols + c] = b;
                }
            var p = new List<int>();
            for (int i = 0; i < 6; i++) if (used[i]) p.Add(i);
            palette = p.ToArray();
            Fill();
        }

        /// <summary>After a cleared or failed shot was shown: the next battlefield, or this one again.</summary>
        public void Next(bool clearedIt)
        {
            if (clearedIt) stage++;
            Load(!clearedIt);
        }

        // ── the bubbles to shoot ────────────────────────────────────────────────────────────────
        void Fill()
        {
            while (queue.Count < 3)
                if (tokens > 0) { tokens--; queue.Add(-1); } else queue.Add(nextRaw++);
        }

        int Raw(int index)
        {
            int size = palette.Length * 2, bag = index / size;
            var random = new Random(unchecked(match.seed * 31 + Map * 7919 + stage * 104729 + bag * 15485863));
            var colors = new int[size];
            for (int i = 0; i < size; i++) colors[i] = palette[i / 2];
            for (int i = size - 1; i > 0; i--) { int j = random.Next(i + 1); (colors[i], colors[j]) = (colors[j], colors[i]); }
            return colors[index % size];
        }

        /// <summary>What the player sees at place 0 (in the shooter), 1 and 2: a colour, or 6 for a rainbow bubble. A colour
        /// that is gone from the board becomes one that is still there.</summary>
        public int Ammo(int place)
        {
            int raw = queue[place];
            if (raw < 0) return Bubble.Wild;
            int color = Raw(raw), present = 0;
            var here = new bool[6];
            for (int i = 0; i < cells.Length; i++)
                if (cells[i].target && cells[i].color >= 0 && cells[i].color < 6 && !here[cells[i].color]) { here[cells[i].color] = true; present++; }
            if (present == 0 || here[color]) return color;
            int pick = raw % present;
            for (int i = 0; i < 6; i++) if (here[i] && pick-- == 0) return i;
            return color;
        }

        public bool Swap()
        {
            if (swapped || Done) return false;
            swapped = true;
            (queue[0], queue[1]) = (queue[1], queue[0]);
            return true;
        }

        // ── the shot ────────────────────────────────────────────────────────────────────────────
        /// <summary>Where a shot at this angle (tenths of a degree from straight up, right is positive) goes. Changes nothing.</summary>
        public BubbleShot Trace(int angle10)
        {
            var shot = new BubbleShot();
            double angle = Math.Max(-MaxAngle, Math.Min(MaxAngle, angle10)) * Math.PI / 1800;
            float dx = (float)Math.Sin(angle), dy = -(float)Math.Cos(angle), x = ShooterX, y = ShooterY, length = 0;
            shot.px.Add(x); shot.py.Add(y);
            for (int bounce = 0; bounce <= MaxBounces; bounce++)
            {
                float wall = dx > 1e-6f ? (Cols - .5f - x) / dx : dx < -1e-6f ? (.5f - x) / dx : float.MaxValue;
                float ceiling = y / -dy, near = Math.Min(wall, ceiling);
                int hit = -1;
                for (int i = 0; i < cells.Length; i++)
                {
                    if (cells[i].color == Bubble.Empty) continue;
                    float rx = X(i / Cols, i % Cols) - x, ry = Y(i / Cols) - y, along = rx * dx + ry * dy;
                    if (along <= 0) continue;
                    float off = rx * rx + ry * ry - along * along;
                    if (off >= Contact * Contact) continue;
                    float t = Math.Max(0, along - (float)Math.Sqrt(Contact * Contact - off));
                    if (t < near) { near = t; hit = i; }
                }
                x += dx * near; y += dy * near; length += near;
                shot.px.Add(x); shot.py.Add(y);
                shot.seconds = length / Speed;
                if (hit >= 0) { Settle(shot, Neighbours[hit], x, y); return shot; }
                if (ceiling <= wall) { Settle(shot, null, x, y); return shot; }
                dx = -dx;
            }
            return shot;
        }

        void Settle(BubbleShot shot, int[] around, float x, float y)
        {
            float best = float.MaxValue;
            int cell = -1, count = around != null ? around.Length : Cols;
            for (int k = 0; k < count; k++)
            {
                int i = around != null ? around[k] : k;
                if (Has(i)) continue;
                float dx = X(i / Cols, i % Cols) - x, dy = Y(i / Cols) - y, d = dx * dx + dy * dy;
                if (d < best - 1e-5f || d < best + 1e-5f && i < cell) { best = d; cell = i; }
            }
            if (cell < 0) return;
            shot.row = cell / Cols;
            shot.col = cell % Cols;
        }

        List<int> Group(int from, int color)
        {
            var seen = new HashSet<int> { from };
            var list = new List<int> { from };
            for (int k = 0; k < list.Count; k++)
                foreach (int n in Neighbours[list[k]])
                    if ((cells[n].color == color || cells[n].color == Bubble.Wild) && seen.Add(n)) list.Add(n);
            return list;
        }

        /// <summary>The traced shot arrives: pops, drops, points and the next bubble to shoot.</summary>
        public void Land(BubbleShot shot)
        {
            shots++;
            shot.color = Ammo(0);
            queue.RemoveAt(0);
            swapped = false;
            if (!shot.lands) { shot.failed = true; streak = 0; Fill(); return; }

            int at = shot.row * Cols + shot.col;
            cells[at] = new Bubble { color = shot.color };
            List<int> group = null;
            if (shot.color == Bubble.Wild)
            {
                for (int color = 0; color < 6; color++)
                {
                    var g = Group(at, color);
                    if (group == null || g.Count > group.Count) group = g;
                }
            }
            else group = Group(at, shot.color);

            if (group.Count >= 3)
            {
                group.Sort();
                var struck = new HashSet<int>(group);
                var work = new Queue<int>(group);
                while (work.Count > 0)
                {
                    int i = work.Dequeue();
                    if (!Has(i)) continue;
                    if (cells[i].frozen) { cells[i].frozen = false; shot.thawed.Add(i); continue; }
                    char special = cells[i].special;
                    Credit(shot, i, 10);
                    shot.popped.Add(i);
                    cells[i] = new Bubble { color = Bubble.Empty };
                    if (special == 'D') { foreach (int n in Neighbours[i]) if (Has(n) && struck.Add(n)) work.Enqueue(n); }
                    else if (special == 'L')
                        for (int c = 0; c < Cols; c++) { int n = i / Cols * Cols + c; if (Has(n) && struck.Add(n)) work.Enqueue(n); }
                }
                Drop(shot);
            }

            bool left = false;
            for (int i = 0; i < cells.Length; i++) left |= cells[i].target;
            if (shot.credited > 0)
            {
                goodShots++;
                streak++;
                if (streak == 3) shot.streakBonus = 100;
                if (streak == 5) shot.streakBonus = 250;
            }
            else streak = 0;
            shot.points += shot.streakBonus;
            if (!left) { shot.cleared = true; shot.points += 500; cleared++; }
            else
                for (int c = 0; c < Cols; c++) shot.failed |= Has(DangerRow * Cols + c);
            score += shot.points;
            Fill();
        }

        void Drop(BubbleShot shot)
        {
            var held = new HashSet<int>();
            var list = new List<int>();
            for (int c = 0; c < Cols; c++) if (Has(c)) { held.Add(c); list.Add(c); }
            for (int k = 0; k < list.Count; k++)
                foreach (int n in Neighbours[list[k]]) if (Has(n) && held.Add(n)) list.Add(n);
            for (int i = 0; i < cells.Length; i++)
            {
                if (!Has(i) || held.Contains(i)) continue;
                Credit(shot, i, 20);
                shot.dropped.Add(i);
                cells[i] = new Bubble { color = Bubble.Empty };
            }
        }

        void Credit(BubbleShot shot, int i, int points)
        {
            if (!cells[i].target || !credited.Add(i)) return;
            shot.points += points;
            shot.credited++;
            destroyed++;
            if (cells[i].special != 0) shot.points += 50;
            if (cells[i].special == 'M')
            {
                int gift = new Random(unchecked(match.seed + Map * 1009 + i * 31)).Next(3);
                if (gift == 2) { tokens++; shot.rainbowEarned = true; } else shot.points += gift == 0 ? 50 : 100;
            }
            if (++creditedHere % 10 == 0) { tokens++; shot.rainbowEarned = true; }
        }
    }

    /// <summary>The five AI levels: how fast it reacts, how many angles it looks at and how often it takes a lesser shot.</summary>
    public sealed class BubbleAi
    {
        static readonly float[] Fast = { 1.6f, 1.2f, .9f, .6f, .25f }, Slow = { 2.8f, 2.2f, 1.6f, 1.1f, .6f };
        static readonly int[] Angles = { 25, 41, 61, 91, 121 }, Reach = { 450, 600, 700, 740, 750 };
        static readonly int[] Slip = { 60, 48, 34, 16, 0 };     // percent

        readonly int level;
        readonly Random random;
        readonly List<(float value, int angle, bool swap)> found = new List<(float, int, bool)>();
        readonly HashSet<int> seen = new HashSet<int>();
        BubbleBoard board;
        int next;

        public BubbleAi(int level, int seed) { this.level = level; random = new Random(seed); }

        public float Reaction() => Fast[level] + (float)random.NextDouble() * (Slow[level] - Fast[level]);

        public void Start(BubbleBoard board) { this.board = board; next = 0; found.Clear(); seen.Clear(); }

        /// <summary>Looks at a few more angles; true when it has chosen.</summary>
        public bool Think(int count, out int angle, out bool swap)
        {
            angle = 0; swap = false;
            int n = Angles[level], total = level >= 2 && !board.swapped ? n * 2 : n;
            for (; count > 0 && next < total; count--, next++)
            {
                bool second = next >= n;
                if (next == n) seen.Clear();
                int a = -Reach[level] + 2 * Reach[level] * (next % n) / (n - 1);
                var shot = board.Trace(a);
                if (level == 0 && shot.px.Count > 2 || level == 1 && shot.px.Count > 3) continue;
                if (shot.lands && !seen.Add(shot.row * 11 + shot.col)) continue;
                found.Add((Value(shot, second), a, second));
            }
            if (next < total) return false;
            if (found.Count == 0) return true;
            found.Sort((p, q) => q.value.CompareTo(p.value));
            int pick = random.Next(100) < Slip[level] ? random.Next(found.Count) : 0;
            angle = found[pick].angle;
            swap = found[pick].swap;
            return true;
        }

        float Value(BubbleShot shot, bool swap)
        {
            if (!shot.lands) return -5000;
            var copy = board.Copy();
            if (swap) copy.Swap();
            copy.Land(shot);
            float value = shot.points + shot.thawed.Count * 9 + shot.popped.Count - shot.row * 1.5f;
            if (shot.failed) value -= 3000;
            if (shot.popped.Count == 0)
            {
                // Next to its own colour it builds a group for later; low on the board it is in the way.
                int near = 0, at = shot.row * 11 + shot.col;
                for (int i = 0; i < copy.cells.Length; i++)
                    if (i != at && copy.cells[i].color == shot.color)
                    {
                        float dx = BubbleBoard.X(i / 11, i % 11) - BubbleBoard.X(shot.row, shot.col), dy = BubbleBoard.Y(i / 11) - BubbleBoard.Y(shot.row);
                        if (dx * dx + dy * dy < 1.3f) near++;
                    }
                value += near * 7 - 12 - Math.Max(0, shot.row - 8) * 14;
                if (shot.color == Bubble.Wild) value -= 40;
            }
            else if (level >= 4)
            {
                // Expert: what the next bubble could do afterwards, over a few angles.
                float best = 0;
                if (!shot.cleared && !shot.failed && shot.points >= 30)
                    for (int a = -600; a <= 600; a += 200)
                    {
                        var s = copy.Trace(a);
                        if (!s.lands) continue;
                        var c = copy.Copy();
                        c.Land(s);
                        best = Math.Max(best, s.points);
                    }
                value += best * .4f;
            }
            return value;
        }
    }
}

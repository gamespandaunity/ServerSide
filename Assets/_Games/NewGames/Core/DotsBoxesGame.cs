using System;
using System.Collections.Generic;

namespace GamesPanda.MiniGames
{
    /// <summary>
    /// Rules and AI of Dots and Boxes, plain C# so the match server can run the same code. Lines are numbered: first the
    /// horizontal ones row by row, then the vertical ones row by row. Closing a box scores 1 and gives another turn.
    /// </summary>
    public sealed class DotsBoxesGame
    {
        public readonly int rows, cols, horizontal, lines;
        public readonly int[] line;         // who drew it, -1 = open
        public readonly int[] box;          // who owns it, -1 = open
        public readonly int[] score = new int[2];
        public int turn, drawn;
        readonly int[] sides;               // lines drawn round each box
        readonly int[][] boxesOf;           // the 1 or 2 boxes a line touches
        readonly int[][] linesOf;           // the 4 lines of a box

        public DotsBoxesGame(int rows, int cols, int first = 0)
        {
            this.rows = rows; this.cols = cols; turn = first;
            horizontal = (rows + 1) * cols;
            lines = horizontal + rows * (cols + 1);
            line = new int[lines]; box = new int[rows * cols]; sides = new int[box.Length];
            for (int i = 0; i < lines; i++) line[i] = -1;
            linesOf = new int[box.Length][];
            var touching = new List<int>[lines];
            for (int i = 0; i < lines; i++) touching[i] = new List<int>(2);
            for (int b = 0; b < box.Length; b++)
            {
                box[b] = -1;
                int r = b / cols, c = b % cols;
                linesOf[b] = new[] { r * cols + c, (r + 1) * cols + c, horizontal + r * (cols + 1) + c, horizontal + r * (cols + 1) + c + 1 };
                foreach (int l in linesOf[b]) touching[l].Add(b);
            }
            boxesOf = new int[lines][];
            for (int i = 0; i < lines; i++) boxesOf[i] = touching[i].ToArray();
        }

        public bool Over => drawn == lines;
        public bool CanDraw(int l) => l >= 0 && l < lines && line[l] < 0;

        /// <summary>Draws a line for the player on turn; closed gets the boxes it completed. False = not allowed.</summary>
        public bool Draw(int l, List<int> closed)
        {
            closed?.Clear();
            if (!CanDraw(l)) return false;
            line[l] = turn;
            drawn++;
            bool any = false;
            foreach (int b in boxesOf[l])
                if (++sides[b] == 4) { box[b] = turn; score[turn]++; closed?.Add(b); any = true; }
            if (!any) turn = 1 - turn;
            return true;
        }

        // ── AI: 0 easy, 1 medium, 2 hard ────────────────────────────────────────────────────────
        public int Think(int level, Random random)
        {
            var closing = new List<int>(); var safe = new List<int>(); var open = new List<int>();
            for (int l = 0; l < lines; l++)
            {
                if (line[l] >= 0) continue;
                open.Add(l);
                bool closes = false, gives = false;
                foreach (int b in boxesOf[l]) { closes |= sides[b] == 3; gives |= sides[b] == 2; }
                if (closes) closing.Add(l); else if (!gives) safe.Add(l);
            }
            if (open.Count == 0) return -1;
            int Any(List<int> from) => from[random.Next(from.Count)];

            if (level <= 0)
            {
                if (closing.Count > 0 && random.Next(100) < 75) return Any(closing);
                return safe.Count > 0 && random.Next(100) < 45 ? Any(safe) : Any(open);
            }
            if (level >= 2 && open.Count <= 11) return Solve(open);
            if (closing.Count > 0)
            {
                if (level >= 2 && safe.Count == 0)
                {
                    int leave = LeaveTwo(closing);
                    if (leave >= 0) return leave;
                }
                return Any(closing);
            }
            if (safe.Count > 0) return Any(safe);
            if (level == 1) return Any(open);
            int best = open[0], least = int.MaxValue;
            foreach (int l in open)
            {
                int cost = Harvest(l);
                if (cost < least) { least = cost; best = l; }
            }
            return best;
        }

        /// <summary>How many boxes the other player can take after this line is drawn.</summary>
        int Harvest(int l)
        {
            var s = (int[])sides.Clone();
            var used = new bool[lines];
            for (int i = 0; i < lines; i++) used[i] = line[i] >= 0;
            void Put(int e) { used[e] = true; foreach (int b in boxesOf[e]) s[b]++; }
            Put(l);
            int taken = 0;
            for (bool more = true; more;)
            {
                more = false;
                for (int b = 0; b < s.Length; b++)
                    if (s[b] == 3)
                        foreach (int e in linesOf[b])
                            if (!used[e]) { Put(e); taken++; more = true; }
            }
            return taken;
        }

        /// <summary>The double-cross: with two boxes left in the last open chain, give both away and keep the move that
        /// forces the other player to open the next chain. -1 when it does not apply.</summary>
        int LeaveTwo(List<int> closing)
        {
            if (closing.Count != 1) return -1;
            int l = closing[0], first = -1, next = -1;
            foreach (int b in boxesOf[l]) { if (sides[b] == 3) first = b; else if (sides[b] == 2) next = b; }
            if (first < 0 || next < 0) return -1;
            int left = box.Length - score[0] - score[1];
            if (left - 2 < 4) return -1;
            foreach (int e in linesOf[next])
            {
                if (line[e] >= 0 || e == l) continue;
                foreach (int b in boxesOf[e]) if (b != next && sides[b] == 2) return -1;      // the chain goes on: take it
                return e;
            }
            return -1;
        }

        /// <summary>Exact play for the last lines.</summary>
        int Solve(List<int> open)
        {
            var memo = new Dictionary<int, int>();
            var s = (int[])sides.Clone();
            // Best (mine - theirs) from here for the player on turn, over the lines still open in the mask.
            int Best(int mask, out int move)
            {
                move = -1;
                if (mask == 0) return 0;
                if (memo.TryGetValue(mask, out int known)) { move = known & 0xff; return (known >> 8) - 128; }
                int best = -1000;
                for (int i = 0; i < open.Count; i++)
                {
                    if ((mask & 1 << i) == 0) continue;
                    int closed = 0;
                    foreach (int b in boxesOf[open[i]]) if (++s[b] == 4) closed++;
                    int rest = Best(mask & ~(1 << i), out _);
                    int value = closed > 0 ? closed + rest : -rest;
                    foreach (int b in boxesOf[open[i]]) s[b]--;
                    if (value > best) { best = value; move = i; }
                }
                memo[mask] = best + 128 << 8 | move;
                return best;
            }
            Best((1 << open.Count) - 1, out int m);
            return open[m];
        }
    }
}

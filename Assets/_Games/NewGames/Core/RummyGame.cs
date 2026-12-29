using System;
using System.Collections.Generic;
using System.IO;

namespace GamesPanda.MiniGames
{
    /// <summary>
    /// The cards of Indian Rummy: 0-51 (clubs, diamonds, hearts, spades; ace to king), 52 and 53 the printed jokers. A second
    /// deck's cards are 54 more: every card has its own number.
    /// </summary>
    public static class RummyCard
    {
        public const int Deck = 54, None = 255;
        public static readonly string[] Suits = { "Clubs", "Diamonds", "Hearts", "Spades" };
        public static readonly string[] Ranks = { "", "A", "2", "3", "4", "5", "6", "7", "8", "9", "10", "J", "Q", "K" };
        public static int Face(int card) => card % Deck;
        public static bool Printed(int card) => card % Deck >= 52;
        public static int Suit(int card) => card % Deck / 13;
        public static int Rank(int card) => Printed(card) ? 0 : card % Deck % 13 + 1;
        public static bool Joker(int card, int wild) => Printed(card) || Rank(card) == wild;
        public static int Points(int card, int wild)
        {
            if (Joker(card, wild)) return 0;
            int r = Rank(card);
            return r == 1 || r >= 10 ? 10 : r;
        }
    }

    public enum Meld : byte { None, Pure, Impure, Set }

    /// <summary>How good 13 cards are, at their best: the owner's five steps, smaller is better.</summary>
    public struct RummyWorth : IComparable<RummyWorth>
    {
        public int group, penalty, melded, pure, sequence;      // group: 1 complete .. 4 no pure sequence
        public int CompareTo(RummyWorth o)
        {
            int c = group.CompareTo(o.group);
            if (c == 0) c = penalty.CompareTo(o.penalty);
            if (c == 0) c = o.melded.CompareTo(melded);
            if (c == 0) c = o.pure.CompareTo(pure);
            return c != 0 ? c : o.sequence.CompareTo(sequence);
        }
        public override string ToString() => $"{group}/{penalty} {melded}/{pure}/{sequence}";
    }

    /// <summary>Melds, declarations and the exact worth of a hand.</summary>
    public static class RummyRules
    {
        /// <summary>What a group of cards is, whatever their order: a pure sequence if it can be one, then impure, then a set.</summary>
        public static Meld Kind(IList<byte> cards, int wild)
        {
            int n = cards.Count;
            if (n < 3 || n > 13) return Meld.None;
            if (Sequence(cards, wild, false)) return Meld.Pure;
            if (Sequence(cards, wild, true)) return Meld.Impure;
            return n <= 4 && Set(cards, wild) ? Meld.Set : Meld.None;
        }

        // A run of n places (ace low or high) that takes every card that is no joker, and at least one card as itself.
        static bool Sequence(IList<byte> cards, int wild, bool jokers)
        {
            int n = cards.Count;
            for (int suit = 0; suit < 4; suit++)
                for (int low = 1; low + n - 1 <= 14; low++)
                {
                    int used = 0, natural = 0, substitutes = 0;
                    bool fits = true;
                    for (int i = 0; i < n && fits; i++)
                    {
                        int c = cards[i], place = -1;
                        if (!RummyCard.Printed(c) && RummyCard.Suit(c) == suit)
                        {
                            int r = RummyCard.Rank(c);
                            if (r >= low && r < low + n) place = r - low;
                            else if (r == 1 && low + n - 1 == 14) place = n - 1;
                            if (place >= 0 && (used >> place & 1) != 0) place = -1;     // that place is taken by its twin
                        }
                        if (place >= 0) { used |= 1 << place; natural++; }
                        else if (jokers && RummyCard.Joker(c, wild)) substitutes++;
                        else fits = false;
                    }
                    if (fits && natural > 0 && (jokers || substitutes == 0)) return true;
                }
            return false;
        }

        static bool Set(IList<byte> cards, int wild)
        {
            // The rank of a card that is no joker; without one, the wild rank itself.
            int rank = 0;
            foreach (byte c in cards) if (!RummyCard.Joker(c, wild)) { rank = RummyCard.Rank(c); break; }
            if (rank == 0) rank = wild;
            int suits = 0, natural = 0;
            foreach (byte c in cards)
            {
                if (RummyCard.Rank(c) == rank && (suits >> RummyCard.Suit(c) & 1) == 0) { suits |= 1 << RummyCard.Suit(c); natural++; }
                else if (!RummyCard.Joker(c, wild)) return false;
            }
            return natural > 0;
        }

        /// <summary>13 cards in groups: two sequences at least, one of them pure, and nothing left over.</summary>
        public static bool Valid(IList<byte[]> groups, int wild)
        {
            int cards = 0, pure = 0, sequences = 0;
            foreach (var g in groups)
            {
                var k = Kind(g, wild);
                if (k == Meld.None) return false;
                cards += g.Length;
                if (k == Meld.Pure) pure++;
                if (k != Meld.Set) sequences++;
            }
            return cards == 13 && pure > 0 && sequences > 1;
        }

        // ── the exact worth of a hand ───────────────────────────────────────────────────────────
        // Every way to lay the cards in separate melds is looked at, from the first card not yet placed on. What has to be
        // remembered of a way is small: sequences (0, 1, 2+), pure ones (0, 1, 2+), the points left over and three counts.
        // Ways that no other way beats in every count are kept.
        struct Way
        {
            public byte pure, sequences, melded, pureCards, sequenceCards; public short left;
            public short pick;      // the meld laid first, -1 for a card left over
            public int rest, from;  // and the way of the cards after it
        }

        public sealed class Solver
        {
            readonly List<Way>[] ways = new List<Way>[1 << 14];
            readonly List<int> used = new List<int>();
            readonly List<int>[] byFirst = new List<int>[14];
            readonly List<(int mask, Meld kind, int n)> melds = new List<(int, Meld, int)>();
            readonly byte[] kinds = new byte[1 << 14];
            byte[] cards = new byte[0];
            int wild, n, points;
            readonly List<byte> group = new List<byte>();

            public Solver() { for (int i = 0; i < 14; i++) byFirst[i] = new List<int>(); }

            void Load(IList<byte> hand, int wildRank)
            {
                foreach (int m in used) ways[m] = null;
                used.Clear();
                n = hand.Count; wild = wildRank;
                cards = new byte[n];
                hand.CopyTo(cards, 0);
                melds.Clear();
                for (int i = 0; i < 14; i++) byFirst[i].Clear();
                Candidates();
                for (int i = 0; i < melds.Count; i++) { int f = 0; while ((melds[i].mask >> f & 1) == 0) f++; byFirst[f].Add(i); }
                points = 0;
                foreach (byte c in cards) points += RummyCard.Points(c, wild);
            }

            // Only sets of cards that can be a meld at all: per suit and for every rank, with the jokers.
            void Candidates()
            {
                int jokers = 0;
                for (int i = 0; i < n; i++) if (RummyCard.Joker(cards[i], wild)) jokers |= 1 << i;
                Array.Clear(kinds, 0, 1 << n);
                for (int suit = 0; suit < 4; suit++)
                {
                    int all = jokers;
                    for (int i = 0; i < n; i++) if (!RummyCard.Printed(cards[i]) && RummyCard.Suit(cards[i]) == suit) all |= 1 << i;
                    Try(all);
                }
                for (int rank = 1; rank <= 13; rank++)
                {
                    int all = jokers, own = 0;
                    for (int i = 0; i < n; i++) if (RummyCard.Rank(cards[i]) == rank) { all |= 1 << i; own++; }
                    if (own > 0) Try(all, 4);
                }
            }

            void Try(int all, int most = 13)
            {
                for (int m = all; m > 0; m = (m - 1) & all)
                {
                    if (kinds[m] != 0) continue;
                    int count = Bits(m);
                    if (count < 3 || count > most) continue;
                    group.Clear();
                    int natural = 0;
                    for (int i = 0; i < n; i++) if ((m >> i & 1) != 0) { group.Add(cards[i]); if (!RummyCard.Joker(cards[i], wild)) natural++; }
                    // More jokers than a meld needs never help: they cost nothing when they are left over... but a complete
                    // hand must place them all, so every size is kept.
                    var k = Kind(group, wild);
                    if (k == Meld.None) continue;
                    kinds[m] = (byte)k;
                    melds.Add((m, k, count));
                }
            }

            static int Bits(int m) { int c = 0; while (m != 0) { m &= m - 1; c++; } return c; }

            List<Way> Solve(int left)       // left: the cards not yet placed
            {
                if (ways[left] != null) return ways[left];
                var list = ways[left] = new List<Way>();
                used.Add(left);
                if (left == 0) { list.Add(new Way { pick = -2 }); return list; }
                int first = 0;
                while ((left >> first & 1) == 0) first++;
                int rest = left & ~(1 << first);
                var next = Solve(rest);
                int cost = RummyCard.Points(cards[first], wild);
                for (int i = 0; i < next.Count; i++) { var w = next[i]; w.left += (short)cost; w.pick = -1; w.rest = rest; w.from = i; Keep(list, w); }
                foreach (int mi in byFirst[first])
                {
                    var meld = melds[mi];
                    if ((meld.mask & left) != meld.mask) continue;
                    rest = left & ~meld.mask;
                    next = Solve(rest);
                    for (int i = 0; i < next.Count; i++)
                    {
                        var w = next[i];
                        w.melded += (byte)meld.n;
                        if (meld.kind == Meld.Pure) { w.pure = (byte)Math.Min(2, w.pure + 1); w.pureCards += (byte)meld.n; }
                        if (meld.kind != Meld.Set) { w.sequences = (byte)Math.Min(2, w.sequences + 1); w.sequenceCards += (byte)meld.n; }
                        w.pick = (short)mi; w.rest = rest; w.from = i;
                        Keep(list, w);
                    }
                }
                return list;
            }

            static void Keep(List<Way> list, Way w)
            {
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var o = list[i];
                    if (o.pure != w.pure || o.sequences != w.sequences) continue;
                    if (o.left <= w.left && o.melded >= w.melded && o.pureCards >= w.pureCards && o.sequenceCards >= w.sequenceCards) return;
                    if (w.left <= o.left && w.melded >= o.melded && w.pureCards >= o.pureCards && w.sequenceCards >= o.sequenceCards) list.RemoveAt(i);
                }
                list.Add(w);
            }

            /// <summary>The best way to lay the cards; groups (if given) receives its melds, then the cards left over.</summary>
            public RummyWorth Best(IList<byte> hand, int wildRank, List<byte[]> groups = null)
            {
                Load(hand, wildRank);
                var list = Solve((1 << n) - 1);
                int at = -1;
                var best = new RummyWorth { group = 9 };
                for (int i = 0; i < list.Count; i++)
                {
                    var v = Worth(list[i]);
                    if (at < 0 || v.CompareTo(best) < 0) { best = v; at = i; }
                }
                if (groups != null) Groups(list[at], groups);
                return best;
            }

            RummyWorth Worth(Way w)
            {
                var v = new RummyWorth { melded = w.melded, pure = w.pureCards, sequence = w.sequenceCards };
                if (w.pure == 0) { v.group = 4; v.penalty = points; }
                else if (w.sequences > 1) { v.group = w.melded == n ? 1 : 2; v.penalty = w.left; }
                else
                {
                    v.group = 3;        // everything outside the pure sequence counts, sets too
                    v.penalty = points - PurePoints(w);
                }
                return v;
            }

            // The points of the only pure sequence: looked up along the way.
            int PurePoints(Way w)
            {
                while (w.pick != -2)
                {
                    if (w.pick >= 0 && melds[w.pick].kind == Meld.Pure)
                    {
                        int sum = 0;
                        for (int i = 0; i < n; i++) if ((melds[w.pick].mask >> i & 1) != 0) sum += RummyCard.Points(cards[i], wild);
                        return sum;
                    }
                    w = ways[w.rest][w.from];
                }
                return 0;
            }

            void Groups(Way w, List<byte[]> groups)
            {
                groups.Clear();
                var alone = new List<byte>();
                int left = (1 << n) - 1;
                while (w.pick != -2)
                {
                    if (w.pick >= 0)
                    {
                        var g = new List<byte>();
                        for (int i = 0; i < n; i++) if ((melds[w.pick].mask >> i & 1) != 0) g.Add(cards[i]);
                        groups.Add(g.ToArray());
                    }
                    else { int f = 0; while ((left >> f & 1) == 0) f++; alone.Add(cards[f]); }
                    left = w.rest;
                    w = ways[w.rest][w.from];
                }
                if (alone.Count > 0) groups.Add(alone.ToArray());
            }
        }
    }

    /// <summary>What happened, for everyone at the table to see.</summary>
    public struct RummyEvent
    {
        public const byte DrawClosed = 1, DrawOpen = 2, Discard = 3, Drop = 4, Wrong = 5, Missed = 6, Out = 7, Recycle = 8, Declare = 9, End = 10;
        public byte what, seat, card, extra;
        public RummyEvent(byte what, int seat, int card = RummyCard.None, int extra = 0) { this.what = what; this.seat = (byte)seat; this.card = (byte)card; this.extra = (byte)extra; }
    }

    /// <summary>All that one seat may know.</summary>
    public sealed class RummyView
    {
        public int seats, me, current, wildCard, open = RummyCard.None, stock, drawn = RummyCard.None, turn, winner = -1;
        public bool hasDrawn, drawnOpen, canClosed, over;
        public byte reason;
        public float matchLeft, turnLeft;
        public readonly List<byte> hand = new List<byte>();
        public byte[] counts, missed;
        public bool[] outs;
        /// <summary>The open pile, oldest first: everybody has seen these cards.</summary>
        public readonly List<byte> pile = new List<byte>();
        // once it is over
        public byte[][] left;
        public RummyWorth[] worth;
        public byte[] ranks;

        public int Wild => RummyCard.Rank(wildCard);
        public bool MyTurn => !over && current == me;
        public bool MayDraw => MyTurn && !hasDrawn;
        public bool MayDiscard(int card) => MyTurn && hasDrawn && hand.Contains((byte)card) && !(drawnOpen && card == drawn);

        public byte[] Pack()
        {
            using (var m = new MemoryStream())
            {
                var w = new BinaryWriter(m);
                foreach (int v in new[] { seats, me, current, wildCard, open, stock, drawn }) w.Write((byte)v);
                w.Write((ushort)turn); w.Write((sbyte)winner);
                w.Write((byte)((hasDrawn ? 1 : 0) | (drawnOpen ? 2 : 0) | (canClosed ? 4 : 0) | (over ? 8 : 0)));
                w.Write(reason); w.Write(matchLeft); w.Write(turnLeft);
                w.Write((byte)hand.Count); w.Write(hand.ToArray());
                w.Write((byte)pile.Count); w.Write(pile.ToArray());
                w.Write(counts); w.Write(missed);
                for (int i = 0; i < seats; i++) w.Write(outs[i]);
                if (over)
                    for (int i = 0; i < seats; i++)
                    {
                        w.Write((byte)left[i].Length); w.Write(left[i]); w.Write(ranks[i]);
                        w.Write((byte)worth[i].group); w.Write((byte)worth[i].penalty); w.Write((byte)worth[i].melded); w.Write((byte)worth[i].pure); w.Write((byte)worth[i].sequence);
                    }
                w.Flush();
                return m.ToArray();
            }
        }

        public static RummyView Unpack(BinaryReader r)
        {
            var v = new RummyView { seats = r.ReadByte(), me = r.ReadByte(), current = r.ReadByte(), wildCard = r.ReadByte(), open = r.ReadByte(), stock = r.ReadByte(), drawn = r.ReadByte(), turn = r.ReadUInt16(), winner = r.ReadSByte() };
            int f = r.ReadByte();
            v.hasDrawn = (f & 1) != 0; v.drawnOpen = (f & 2) != 0; v.canClosed = (f & 4) != 0; v.over = (f & 8) != 0;
            v.reason = r.ReadByte(); v.matchLeft = r.ReadSingle(); v.turnLeft = r.ReadSingle();
            v.hand.AddRange(r.ReadBytes(r.ReadByte()));
            v.pile.AddRange(r.ReadBytes(r.ReadByte()));
            v.counts = r.ReadBytes(v.seats); v.missed = r.ReadBytes(v.seats);
            v.outs = new bool[v.seats];
            for (int i = 0; i < v.seats; i++) v.outs[i] = r.ReadBoolean();
            if (!v.over) return v;
            v.left = new byte[v.seats][]; v.ranks = new byte[v.seats]; v.worth = new RummyWorth[v.seats];
            for (int i = 0; i < v.seats; i++)
            {
                v.left[i] = r.ReadBytes(r.ReadByte()); v.ranks[i] = r.ReadByte();
                v.worth[i] = new RummyWorth { group = r.ReadByte(), penalty = r.ReadByte(), melded = r.ReadByte(), pure = r.ReadByte(), sequence = r.ReadByte() };
            }
            return v;
        }
    }

    /// <summary>
    /// 13-card Indian Rummy (owner's specification v1.0, 29 Dec 2026) in plain C#: one round for 2, 4 or 6 seats. It holds
    /// every card, so online it lives on the match server only; phones get <see cref="View"/>.
    /// </summary>
    public sealed class RummyGame
    {
        public const float TurnSeconds = 20f;
        public const byte Declared = 1, TimeLimit = 2, LastSeat = 3, Cancelled = 4;
        public static float MatchSeconds(int seats, bool ai) => ai ? 300 : seats <= 2 ? 360 : seats <= 4 ? 600 : 900;

        public readonly int seats, total;
        public readonly List<byte>[] hands;
        public readonly List<byte> stock = new List<byte>(), pile = new List<byte>();
        public readonly bool[] outs;
        public readonly byte[] missed, ranks;
        public readonly RummyWorth[] worth;
        public int current, wildCard, turn, drawn = RummyCard.None, winner = -1;
        public bool hasDrawn, drawnOpen, over;
        public byte reason;
        public float matchLeft, turnLeft;
        public readonly List<RummyEvent> events = new List<RummyEvent>();
        readonly Dice recycle;

        public int Wild => RummyCard.Rank(wildCard);
        public int Open => pile.Count > 0 ? pile[pile.Count - 1] : RummyCard.None;
        public bool CanClosed => stock.Count > 0 || pile.Count > 1;

        public RummyGame(int seats, ulong seed, bool ai = false)
        {
            this.seats = seats;
            total = RummyCard.Deck * (seats > 2 ? 2 : 1);
            hands = new List<byte>[seats]; outs = new bool[seats]; missed = new byte[seats]; ranks = new byte[seats]; worth = new RummyWorth[seats];
            var dice = new Dice(Dice.Mix(seed, 11));
            recycle = new Dice(Dice.Mix(seed, 12));
            for (int i = 0; i < total; i++) stock.Add((byte)i);
            dice.Shuffle(stock);
            for (int s = 0; s < seats; s++) hands[s] = new List<byte>();
            for (int n = 0; n < 13; n++) for (int s = 0; s < seats; s++) hands[s].Add(Take());
            int at = stock.Count - 1;       // the first card that is no printed joker shows the wild rank
            while (RummyCard.Printed(stock[at])) at--;
            wildCard = stock[at];
            stock.RemoveAt(at);
            dice.Shuffle(stock);
            pile.Add(Take());
            current = new Dice(Dice.Mix(seed, 13)).Below(seats);
            matchLeft = MatchSeconds(seats, ai);
            turnLeft = TurnSeconds;
        }

        byte Take() { byte c = stock[stock.Count - 1]; stock.RemoveAt(stock.Count - 1); return c; }
        void Say(byte what, int seat, int card = RummyCard.None, int extra = 0) => events.Add(new RummyEvent(what, seat, card, extra));

        public RummyView View(int seat)
        {
            var v = new RummyView
            {
                seats = seats, me = seat, current = current, wildCard = wildCard, open = Open, stock = stock.Count, turn = turn, winner = winner, hasDrawn = hasDrawn, drawnOpen = drawnOpen,
                drawn = seat == current || drawnOpen ? drawn : RummyCard.None,
                canClosed = CanClosed, over = over, reason = reason, matchLeft = matchLeft, turnLeft = turnLeft,
                counts = new byte[seats], missed = (byte[])missed.Clone(), outs = (bool[])outs.Clone(),
            };
            v.hand.AddRange(hands[seat]);
            v.pile.AddRange(pile);
            for (int i = 0; i < seats; i++) v.counts[i] = (byte)hands[i].Count;
            if (over)
            {
                v.left = new byte[seats][];
                for (int i = 0; i < seats; i++) v.left[i] = hands[i].ToArray();
                v.ranks = (byte[])ranks.Clone(); v.worth = (RummyWorth[])worth.Clone();
            }
            return v;
        }

        // ── moves ───────────────────────────────────────────────────────────────────────────────
        public bool Draw(int seat, bool open)
        {
            if (over || seat != current || hasDrawn) return false;
            if (open)
            {
                if (pile.Count == 0) return false;
                drawn = Open;
                pile.RemoveAt(pile.Count - 1);
            }
            else
            {
                if (!CanClosed) return false;
                if (stock.Count == 0)
                {
                    byte top = (byte)Open;
                    pile.RemoveAt(pile.Count - 1);
                    stock.AddRange(pile);
                    pile.Clear();
                    pile.Add(top);
                    recycle.Shuffle(stock);
                    Say(RummyEvent.Recycle, seat);
                }
                drawn = Take();
            }
            hands[seat].Add((byte)drawn);
            hasDrawn = true;
            drawnOpen = open;
            Say(open ? RummyEvent.DrawOpen : RummyEvent.DrawClosed, seat, open ? drawn : RummyCard.None);
            return true;
        }

        bool MayDiscard(int seat, int card) => !over && seat == current && hasDrawn && hands[seat].Contains((byte)card) && !(drawnOpen && card == drawn);

        void Put(int seat, int card)
        {
            hands[seat].Remove((byte)card);
            pile.Add((byte)card);
            hasDrawn = false; drawnOpen = false; drawn = RummyCard.None;
        }

        public bool Discard(int seat, int card)
        {
            if (!MayDiscard(seat, card)) return false;
            Put(seat, card);
            missed[seat] = 0;
            Say(RummyEvent.Discard, seat, card);
            Next();
            return true;
        }

        /// <summary>The final discard and the other 13 cards in groups. A wrong one puts the player out; false only if it may
        /// not be made at all (not the turn, not these cards).</summary>
        public bool Declare(int seat, int card, IList<byte[]> groups)
        {
            if (!MayDiscard(seat, card)) return false;
            var rest = new List<byte>(hands[seat]);
            rest.Remove((byte)card);
            foreach (var g in groups) foreach (byte c in g) if (!rest.Remove(c)) return false;
            if (rest.Count > 0) return false;
            Put(seat, card);
            Say(RummyEvent.Declare, seat, card);
            if (!RummyRules.Valid(groups, Wild)) { Say(RummyEvent.Wrong, seat); Out(seat); return true; }
            winner = seat;
            End(Declared);
            return true;
        }

        /// <summary>The player gives up (or left the match).</summary>
        public void Drop(int seat)
        {
            if (over || seat < 0 || seat >= seats || outs[seat]) return;
            if (seat == current && hasDrawn) { int c = Forced(seat); Put(seat, c); Say(RummyEvent.Discard, seat, c); }
            Say(RummyEvent.Drop, seat);
            Out(seat);
        }

        void Out(int seat)
        {
            outs[seat] = true;
            Say(RummyEvent.Out, seat);
            int left = 0, last = -1;
            for (int s = 0; s < seats; s++) if (!outs[s]) { left++; last = s; }
            if (left == 0) { End(Cancelled); return; }
            if (left == 1) { winner = last; End(LastSeat); return; }
            if (seat == current) Next();
        }

        void Next()
        {
            do current = (current + 1) % seats; while (outs[current]);
            hasDrawn = false; drawnOpen = false; drawn = RummyCard.None;
            turn++;
            turnLeft = TurnSeconds;
        }

        // The card the clock throws away: the drawn one, or else the dearest (the lower number first).
        int Forced(int seat)
        {
            if (!drawnOpen) return drawn;
            int best = -1;
            foreach (byte c in hands[seat])
            {
                if (c == drawn) continue;
                int p = RummyCard.Points(c, Wild), b = best < 0 ? -1 : RummyCard.Points(best, Wild);
                if (p > b || p == b && c < best) best = c;
            }
            return best;
        }

        public void Advance(float dt)
        {
            if (over) return;
            matchLeft -= dt;
            turnLeft -= dt;
            if (matchLeft <= 0)
            {
                matchLeft = 0;
                if (hasDrawn) { int c = Forced(current), s = current; Put(s, c); Say(RummyEvent.Discard, s, c); }
                End(TimeLimit);
                return;
            }
            if (turnLeft > 0) return;
            int seat = current;
            Say(RummyEvent.Missed, seat, RummyCard.None, missed[seat] + 1);
            bool third = ++missed[seat] >= 3;
            if (!hasDrawn && !third) { if (!Draw(seat, false)) Draw(seat, true); }
            if (hasDrawn) { int c = Forced(seat); Put(seat, c); Say(RummyEvent.Discard, seat, c); }
            if (third) Out(seat); else Next();
        }

        void End(byte why)
        {
            over = true;
            reason = why;
            var solver = new RummyRules.Solver();
            for (int s = 0; s < seats; s++) worth[s] = solver.Best(hands[s], Wild);
            for (int s = 0; s < seats; s++)
            {
                int better = 0;
                for (int o = 0; o < seats; o++) if (o != s && Before(o, s)) better++;
                ranks[s] = (byte)(better + 1);
            }
            if (why == TimeLimit)
            {
                int first = 0;
                for (int s = 0; s < seats; s++) if (ranks[s] == 1) { first++; winner = s; }
                if (first > 1) winner = -1;
            }
            Say(RummyEvent.End, winner < 0 ? RummyCard.None : winner, RummyCard.None, why);
        }

        bool Before(int a, int b)
        {
            if (a == winner || b == winner) return a == winner;
            if (outs[a] != outs[b]) return outs[b];
            return worth[a].CompareTo(worth[b]) < 0;
        }
    }

    public struct RummyMove
    {
        public const byte DrawClosed = 1, DrawOpen = 2, Discard = 3, Declare = 4, Drop = 5;
        public byte what, card;
        public List<byte[]> groups;

        public bool Do(RummyGame g, int seat)
        {
            switch (what)
            {
                case DrawClosed: return g.Draw(seat, false);
                case DrawOpen: return g.Draw(seat, true);
                case Discard: return g.Discard(seat, card);
                case Declare: return g.Declare(seat, card, groups);
                case Drop: g.Drop(seat); return true;
            }
            return false;
        }

        public byte[] Pack()
        {
            var b = new List<byte> { what, card };
            if (groups != null) foreach (var g in groups) { b.Add((byte)g.Length); b.AddRange(g); }
            return b.ToArray();
        }

        public static RummyMove Unpack(byte[] b)
        {
            var m = new RummyMove { what = b.Length > 0 ? b[0] : (byte)0, card = b.Length > 1 ? b[1] : (byte)RummyCard.None };
            if (m.what != Declare) return m;
            m.groups = new List<byte[]>();
            for (int i = 2; i < b.Length;)
            {
                int n = Math.Min(b[i], b.Length - i - 1);
                var g = new byte[n];
                Array.Copy(b, i + 1, g, 0, n);
                m.groups.Add(g);
                i += n + 1;
            }
            return m;
        }
    }

    /// <summary>The AI player: it sees a <see cref="RummyView"/>, nothing more.</summary>
    public sealed class RummyAi
    {
        public static readonly string[] Levels = { "Easy", "Medium", "Hard" };
        readonly int level;
        readonly Dice dice;
        readonly RummyRules.Solver solver = new RummyRules.Solver();
        readonly List<byte> hand = new List<byte>();

        public RummyAi(int level, ulong seed) { this.level = level; dice = new Dice(seed); }

        public float Delay() => level == 0 ? 1.6f + 1.8f * dice.Unit() : level == 1 ? 1.2f + 1.5f * dice.Unit() : 1f + 1.1f * dice.Unit();

        public RummyMove Choose(RummyView v)
        {
            hand.Clear();
            hand.AddRange(v.hand);
            if (!v.hasDrawn)
            {
                bool open = v.open != RummyCard.None && WantsOpen(v);
                return new RummyMove { what = open || !v.canClosed ? RummyMove.DrawOpen : RummyMove.DrawClosed };
            }
            // Out at once if any discard leaves a complete hand.
            byte best = 0;
            float least = float.MaxValue;
            foreach (byte c in v.hand)
            {
                if (!v.MayDiscard(c)) continue;
                hand.Remove(c);
                var w = solver.Best(hand, v.Wild);
                if (w.group == 1)
                {
                    var groups = new List<byte[]>();
                    solver.Best(hand, v.Wild, groups);
                    return new RummyMove { what = RummyMove.Declare, card = c, groups = groups };
                }
                float cost = Cost(w, v, c);
                hand.Add(c);
                if (cost < least) { least = cost; best = c; }
            }
            return new RummyMove { what = RummyMove.Discard, card = best };
        }

        bool WantsOpen(RummyView v)
        {
            if (RummyCard.Joker(v.open, v.Wild)) return true;
            float now = Cost(solver.Best(hand, v.Wild), v, RummyCard.None), least = float.MaxValue;
            hand.Add((byte)v.open);
            foreach (byte c in v.hand)
            {
                hand.Remove(c);
                least = Math.Min(least, Cost(solver.Best(hand, v.Wild), v, c));
                hand.Add(c);
            }
            hand.Remove((byte)v.open);
            // The closed card is worth something too: on average it helps a little.
            return least < now - (level == 0 ? 6 : level == 1 ? 7 : 8);
        }

        /// <summary>What is still missing (smaller is better), for the 13 cards in "hand" after throwing away a card.</summary>
        float Cost(RummyWorth w, RummyView v, int thrown)
        {
            float cost = w.group * 34 + w.penalty - w.melded * 3 - w.pure * (w.group == 4 ? 6 : 1.5f) - w.sequence * 1.5f;
            if (thrown != RummyCard.None && RummyCard.Joker(thrown, v.Wild)) cost += 60;
            cost -= Near(v) * (level == 0 ? .5f : 1);
            if (level == 0) cost += dice.Unit() * 14;
            if (level == 2 && thrown != RummyCard.None) cost += Danger(v, thrown);
            return cost;
        }

        // Pairs that wait for a third card: neighbours in a suit and pairs of a rank, counted by the cards that would complete
        // them and have not been seen.
        float Near(RummyView v)
        {
            float sum = 0;
            int decks = v.seats > 2 ? 2 : 1;
            for (int i = 0; i < hand.Count; i++)
            {
                if (RummyCard.Printed(hand[i])) continue;
                int r = RummyCard.Rank(hand[i]), s = RummyCard.Suit(hand[i]);
                for (int j = i + 1; j < hand.Count; j++)
                {
                    if (RummyCard.Printed(hand[j])) continue;
                    int q = RummyCard.Rank(hand[j]), t = RummyCard.Suit(hand[j]);
                    if (s == t)
                    {
                        int lo = Math.Min(r, q), hi = Math.Max(r, q);
                        if (lo == 1 && hi >= 12) { lo = hi; hi = 14; }
                        if (hi - lo == 1) sum += 1.6f * (Free(v, lo - 1, s, decks) + Free(v, hi + 1, s, decks));
                        else if (hi - lo == 2) sum += 1.6f * Free(v, lo + 1, s, decks);
                    }
                    else if (r == q) for (int k = 0; k < 4; k++) if (k != s && k != t) sum += .9f * Free(v, r, k, decks);
                }
            }
            return Math.Min(sum, 26);
        }

        float Free(RummyView v, int rank, int suit, int decks)
        {
            if (rank == 14) rank = 1;
            if (rank < 1 || rank > 13) return 0;
            if (level == 0) return .6f;
            int left = decks, face = suit * 13 + rank - 1;
            foreach (byte c in hand) if (RummyCard.Face(c) == face) left--;
            foreach (byte c in v.pile) if (RummyCard.Face(c) == face) left--;
            if (RummyCard.Face(v.wildCard) == face) left--;
            return Math.Max(0, left) / (float)decks;
        }

        // What the others have been throwing away they do not collect; what they picked up, they do.
        float Danger(RummyView v, int card)
        {
            int r = RummyCard.Rank(card), s = RummyCard.Suit(card);
            float d = 2;
            foreach (byte c in v.pile)
            {
                int q = RummyCard.Rank(c), t = RummyCard.Suit(c);
                if (q == r || t == s && Math.Abs(q - r) <= 1) d -= .7f;
            }
            foreach (byte c in taken)
            {
                int q = RummyCard.Rank(c), t = RummyCard.Suit(c);
                if (q == r || t == s && Math.Abs(q - r) <= 2) d += 3;
            }
            return Math.Max(0, d);
        }

        readonly List<byte> taken = new List<byte>();
        /// <summary>Tell it what everyone at the table saw: a card another player took from the open pile.</summary>
        public void Saw(RummyEvent e, int me) { if (e.what == RummyEvent.DrawOpen && e.seat != me) taken.Add(e.card); }
    }
}

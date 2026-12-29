using System;
using System.Collections.Generic;
using System.IO;

namespace GamesPanda.MiniGames
{
    /// <summary>Random numbers that are the same on every machine for the same seed.</summary>
    public sealed class Dice
    {
        ulong s;
        public Dice(ulong seed) { s = seed; Next(); }
        public static ulong Mix(ulong seed, ulong stream) { var d = new Dice(seed ^ stream * 0x9E3779B97F4A7C15UL); return d.Next(); }
        ulong Next()
        {
            ulong z = s += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
        /// <summary>0 .. n-1, every value equally likely.</summary>
        public int Below(int n)
        {
            ulong limit = ulong.MaxValue - ulong.MaxValue % (ulong)n, v;
            do v = Next(); while (v >= limit);
            return (int)(v % (ulong)n);
        }
        public float Unit() => (Next() >> 40) / (float)(1 << 24);
        public void Shuffle<T>(IList<T> list)
        {
            for (int i = list.Count - 1; i > 0; i--) { int j = Below(i + 1); T t = list[i]; list[i] = list[j]; list[j] = t; }
        }
    }

    /// <summary>
    /// A card of Panda Card Clash is a number 0-87. 0-83: four colours of 21 (1-9 twice, Pulse, Shield, Lock); 84-87: Prism.
    /// </summary>
    public static class ClashCard
    {
        public const int Count = 88, None = 255;
        public const int Blue = 0, Green = 1, Red = 2, Yellow = 3, NoColor = 4;
        public const int Number = 0, Pulse = 1, Shield = 2, Lock = 3, Prism = 4;
        public static readonly string[] Colors = { "BLUE", "GREEN", "RED", "YELLOW", "" };

        public static int Color(int card) => card >= 84 ? NoColor : card / 21;
        public static int Kind(int card) { if (card >= 84) return Prism; int i = card % 21; return i < 18 ? Number : i - 17; }
        public static int Rank(int card) => Kind(card) == Number ? card % 21 / 2 + 1 : 0;
        public static int Points(int card) { int k = Kind(card); return k == Number ? Rank(card) : k == Prism ? 25 : 15; }

        /// <summary>May this card go on the discard pile? <paramref name="drawn"/> is the card just drawn, or None.</summary>
        public static bool Fits(int card, int top, int active, bool locked, int drawn)
        {
            if (drawn != None && card != drawn) return false;
            int kind = Kind(card);
            if (locked) return kind == Number && Color(card) == active;
            if (kind == Prism || Color(card) == active) return true;
            int on = Kind(top);
            return kind == on && on != Prism && (kind != Number || Rank(card) == Rank(top));
        }
    }

    /// <summary>What happened, for everyone at the table to see. Which card was drawn is only in its owner's view.</summary>
    public struct ClashEvent
    {
        public const byte Play = 1, Draw = 2, Pass = 3, Pulse = 4, Block = 5, Lock = 6, Late = 7, Out = 8, Recycle = 9, End = 10;
        public byte what, seat, card, extra;        // Play: card, colour now; Draw / Pulse: how many cards; Late: a turn that ran out
        public ClashEvent(byte what, int seat, int card = ClashCard.None, int extra = 0) { this.what = what; this.seat = (byte)seat; this.card = (byte)card; this.extra = (byte)extra; }
    }

    /// <summary>All that one seat may know: its own cards and what lies open. The screen and the AI see nothing else.</summary>
    public sealed class ClashView
    {
        public int seats, me, current, top, active, stock, drawn = ClashCard.None, lockedSeat = -1, turn;
        public bool canDraw, over;
        public byte reason;
        public float matchLeft, turnLeft;
        public readonly List<byte> hand = new List<byte>();
        public byte[] counts, points, ranks;        // points and ranks once the match is over
        public bool[] shield, away;
        /// <summary>The cards lying in the discard pile: everybody has seen them.</summary>
        public readonly List<byte> discards = new List<byte>();
        /// <summary>Once the match is over: every seat's last cards, laid open.</summary>
        public byte[][] left;

        public bool MyTurn => !over && current == me;
        public bool Fits(int card) => ClashCard.Fits(card, top, active, lockedSeat == current, drawn);
        public bool AnyFits() { foreach (byte c in hand) if (Fits(c)) return true; return false; }
        public bool MayDraw => MyTurn && drawn == ClashCard.None && canDraw && !AnyFits();
        public bool MayPass => MyTurn && (drawn != ClashCard.None || !canDraw && !AnyFits());

        public byte[] Pack()
        {
            using (var m = new MemoryStream())
            {
                var w = new BinaryWriter(m);
                w.Write((byte)seats); w.Write((byte)me); w.Write((byte)current); w.Write((byte)top); w.Write((byte)active); w.Write((byte)stock);
                w.Write((byte)drawn); w.Write((sbyte)lockedSeat); w.Write((ushort)turn); w.Write(canDraw); w.Write(over); w.Write(reason);
                w.Write(matchLeft); w.Write(turnLeft);
                w.Write((byte)hand.Count); w.Write(hand.ToArray());
                w.Write((byte)discards.Count); w.Write(discards.ToArray());
                w.Write(counts); w.Write(points); w.Write(ranks);
                for (int i = 0; i < seats; i++) w.Write((byte)((shield[i] ? 1 : 0) | (away[i] ? 2 : 0)));
                if (over) for (int i = 0; i < seats; i++) { w.Write((byte)left[i].Length); w.Write(left[i]); }
                w.Flush();
                return m.ToArray();
            }
        }

        public static ClashView Unpack(BinaryReader r)
        {
            var v = new ClashView { seats = r.ReadByte(), me = r.ReadByte(), current = r.ReadByte(), top = r.ReadByte(), active = r.ReadByte(), stock = r.ReadByte(),
                drawn = r.ReadByte(), lockedSeat = r.ReadSByte(), turn = r.ReadUInt16(), canDraw = r.ReadBoolean(), over = r.ReadBoolean(), reason = r.ReadByte(),
                matchLeft = r.ReadSingle(), turnLeft = r.ReadSingle() };
            v.hand.AddRange(r.ReadBytes(r.ReadByte()));
            v.discards.AddRange(r.ReadBytes(r.ReadByte()));
            v.counts = r.ReadBytes(v.seats); v.points = r.ReadBytes(v.seats); v.ranks = r.ReadBytes(v.seats);
            v.shield = new bool[v.seats]; v.away = new bool[v.seats];
            for (int i = 0; i < v.seats; i++) { int f = r.ReadByte(); v.shield[i] = (f & 1) != 0; v.away[i] = (f & 2) != 0; }
            if (v.over) { v.left = new byte[v.seats][]; for (int i = 0; i < v.seats; i++) v.left[i] = r.ReadBytes(r.ReadByte()); }
            return v;
        }
    }

    /// <summary>
    /// Panda Card Clash 3D (owner's specification v1.0, 28 Dec 2026) in plain C#: one timed hand for 2 or 4 seats. It holds
    /// every card, so online it lives on the match server only; phones get <see cref="View"/>.
    /// </summary>
    public sealed class CardClashGame
    {
        public const int HandSize = 7;
        public const float TurnSeconds = 10f;
        /// <summary>A player who can neither play nor draw passes by themselves after this long.</summary>
        const float StuckSeconds = 1.2f;
        public const byte EmptyHand = 1, TimeLimit = 2, Blocked = 3, LastSeat = 4, NoContest = 5;
        public static float MatchSeconds(int seats) => seats > 2 ? 300f : 180f;

        public readonly int seats;
        public readonly List<byte>[] hands;
        public readonly List<byte> stock = new List<byte>(), discard = new List<byte>();
        public readonly bool[] shield, away;
        public int current, active, turn, lockedSeat = -1, drawn = ClashCard.None;
        public float matchLeft, turnLeft;
        public bool over;
        public byte reason;
        public readonly byte[] ranks, points;
        /// <summary>What happened since the reader last emptied it.</summary>
        public readonly List<ClashEvent> events = new List<ClashEvent>();
        readonly Dice recycle;
        int blockedTurns;

        public CardClashGame(int seats, ulong seed)
        {
            this.seats = seats;
            hands = new List<byte>[seats];
            shield = new bool[seats]; away = new bool[seats]; ranks = new byte[seats]; points = new byte[seats];
            var deck = new Dice(Dice.Mix(seed, 1));
            recycle = new Dice(Dice.Mix(seed, 2));
            for (int i = 0; i < ClashCard.Count; i++) stock.Add((byte)i);
            deck.Shuffle(stock);
            for (int s = 0; s < seats; s++) hands[s] = new List<byte>();
            for (int n = 0; n < HandSize; n++) for (int s = 0; s < seats; s++) hands[s].Add(Take());
            // The first number turned up starts the discard pile; action cards met on the way go back in.
            var aside = new List<byte>();
            byte first = Take();
            while (ClashCard.Kind(first) != ClashCard.Number) { aside.Add(first); first = Take(); }
            discard.Add(first);
            active = ClashCard.Color(first);
            if (aside.Count > 0) { stock.AddRange(aside); deck.Shuffle(stock); }
            current = new Dice(Dice.Mix(seed, 3)).Below(seats);
            matchLeft = MatchSeconds(seats);
            turnLeft = TurnSeconds;
        }

        CardClashGame(ClashView v)      // a guess at the hidden cards, see Guess
        {
            seats = v.seats;
            hands = new List<byte>[seats];
            shield = (bool[])v.shield.Clone(); away = (bool[])v.away.Clone(); ranks = new byte[seats]; points = new byte[seats];
        }

        /// <summary>A full table that this seat could be sitting at: the cards it cannot see are dealt at random.</summary>
        public static CardClashGame Guess(ClashView v, Dice dice)
        {
            var g = new CardClashGame(v, dice);
            return g;
        }

        CardClashGame(ClashView v, Dice dice) : this(v)
        {
            recycle = dice;
            var seen = new bool[ClashCard.Count];
            foreach (byte c in v.hand) seen[c] = true;
            foreach (byte c in v.discards) seen[c] = true;
            var hidden = new List<byte>();
            for (int i = 0; i < ClashCard.Count; i++) if (!seen[i]) hidden.Add((byte)i);
            dice.Shuffle(hidden);
            for (int s = 0; s < seats; s++)
            {
                hands[s] = new List<byte>();
                if (s == v.me) { hands[s].AddRange(v.hand); continue; }
                int n = Math.Min(v.counts[s], hidden.Count);
                hands[s].AddRange(hidden.GetRange(hidden.Count - n, n));
                hidden.RemoveRange(hidden.Count - n, n);
            }
            stock.AddRange(hidden);
            discard.AddRange(v.discards);
            current = v.current; active = v.active; turn = v.turn; lockedSeat = v.lockedSeat; drawn = v.drawn;
            matchLeft = v.matchLeft; turnLeft = v.turnLeft;
        }

        public int Top => discard[discard.Count - 1];
        public bool CanDraw => stock.Count > 0 || discard.Count > 1;
        public bool Fits(int card) => ClashCard.Fits(card, Top, active, lockedSeat == current, drawn);
        public bool AnyFits() { foreach (byte c in hands[current]) if (Fits(c)) return true; return false; }

        public ClashView View(int seat)
        {
            var v = new ClashView
            {
                seats = seats, me = seat, current = current, top = Top, active = active, stock = stock.Count, lockedSeat = lockedSeat, turn = turn,
                // Others see that a card was drawn (its event), not which one.
                drawn = seat == current ? drawn : ClashCard.None,
                canDraw = CanDraw, over = over, reason = reason, matchLeft = matchLeft, turnLeft = turnLeft,
                counts = new byte[seats], points = (byte[])points.Clone(), ranks = (byte[])ranks.Clone(), shield = (bool[])shield.Clone(), away = (bool[])away.Clone(),
            };
            v.hand.AddRange(hands[seat]);
            v.discards.AddRange(discard);
            for (int i = 0; i < seats; i++) v.counts[i] = (byte)hands[i].Count;
            if (over) { v.left = new byte[seats][]; for (int i = 0; i < seats; i++) v.left[i] = hands[i].ToArray(); }
            return v;
        }

        // ── moves ───────────────────────────────────────────────────────────────────────────────
        /// <summary>Puts a card down. A Prism needs one of the four colours, any other card none (NoColor).</summary>
        public bool Play(int seat, int card, int color)
        {
            if (over || seat != current || !hands[seat].Contains((byte)card) || !Fits(card)) return false;
            bool prism = ClashCard.Kind(card) == ClashCard.Prism;
            if (prism ? color < 0 || color > 3 : color != ClashCard.NoColor) return false;
            hands[seat].Remove((byte)card);
            discard.Add((byte)card);
            active = prism ? color : ClashCard.Color(card);
            blockedTurns = 0;
            Say(ClashEvent.Play, seat, card, active);
            if (hands[seat].Count == 0) { End(EmptyHand); return true; }      // the last card has no effect any more
            int next = NextSeat(seat), locks = -1;
            switch (ClashCard.Kind(card))
            {
                case ClashCard.Shield: shield[seat] = true; break;
                case ClashCard.Pulse:
                    if (shield[next]) { shield[next] = false; Say(ClashEvent.Block, next); }
                    else Say(ClashEvent.Pulse, next, ClashCard.None, DrawTo(next, 2));
                    break;
                case ClashCard.Lock: locks = next; Say(ClashEvent.Lock, next); break;
            }
            FinishTurn(locks);
            return true;
        }

        public bool Draw(int seat)
        {
            if (over || seat != current || drawn != ClashCard.None || !CanDraw || AnyFits()) return false;
            DrawOne(seat);
            if (!Fits(drawn)) { Say(ClashEvent.Pass, seat); FinishTurn(-1); }
            return true;
        }

        public bool Pass(int seat)
        {
            if (over || seat != current) return false;
            if (drawn == ClashCard.None) { if (CanDraw || AnyFits()) return false; blockedTurns++; }
            Say(ClashEvent.Pass, seat);
            FinishTurn(-1);
            return true;
        }

        /// <summary>The player gives up: below everyone who stays. Their cards are out of the game.</summary>
        public void Leave(int seat)
        {
            if (over || away[seat]) return;
            away[seat] = true;
            shield[seat] = false;
            blockedTurns = 0;
            Say(ClashEvent.Out, seat);
            int left = 0;
            for (int i = 0; i < seats; i++) if (!away[i]) left++;
            if (left <= 1) { End(left == 1 ? LastSeat : NoContest); return; }
            if (seat == current) FinishTurn(-1);
        }

        public void Advance(float dt)
        {
            if (over) return;
            matchLeft -= dt;
            turnLeft -= dt;
            if (matchLeft <= 0) { matchLeft = 0; End(TimeLimit); return; }
            if (drawn == ClashCard.None && turnLeft < TurnSeconds - StuckSeconds && !CanDraw && !AnyFits()) { Pass(current); return; }
            if (turnLeft > 0) return;
            Say(ClashEvent.Late, current);
            int seat = current;
            if (drawn == ClashCard.None && CanDraw) DrawOne(seat);
            FinishTurn(-1);
        }

        // ── inside ──────────────────────────────────────────────────────────────────────────────
        void Say(byte what, int seat, int card = ClashCard.None, int extra = 0) => events.Add(new ClashEvent(what, seat, card, extra));
        byte Take() { byte c = stock[stock.Count - 1]; stock.RemoveAt(stock.Count - 1); return c; }

        void DrawOne(int seat)
        {
            DrawTo(seat, 1);
            drawn = hands[seat][hands[seat].Count - 1];
            blockedTurns = 0;
            Say(ClashEvent.Draw, seat, ClashCard.None, 1);
        }

        int DrawTo(int seat, int want)
        {
            int got = 0;
            for (; got < want && CanDraw; got++)
            {
                if (stock.Count == 0)
                {
                    byte top = (byte)Top;
                    discard.RemoveAt(discard.Count - 1);
                    stock.AddRange(discard);
                    discard.Clear();
                    discard.Add(top);
                    recycle.Shuffle(stock);
                    Say(ClashEvent.Recycle, seat);
                }
                hands[seat].Add(Take());
            }
            return got;
        }

        public int NextSeat(int seat)
        {
            for (int i = 1; i <= seats; i++) { int s = (seat + i) % seats; if (!away[s]) return s; }
            return seat;
        }

        void FinishTurn(int locks)
        {
            int left = 0;
            for (int i = 0; i < seats; i++) if (!away[i]) left++;
            if (blockedTurns >= left) { End(Blocked); return; }
            current = NextSeat(current);
            lockedSeat = locks;
            drawn = ClashCard.None;
            shield[current] = false;        // not used until now: gone
            turn++;
            turnLeft = TurnSeconds;
        }

        void End(byte why)
        {
            over = true;
            reason = why;
            for (int s = 0; s < seats; s++)
            {
                int sum = 0;
                foreach (byte c in hands[s]) sum += ClashCard.Points(c);
                points[s] = (byte)Math.Min(255, sum);
            }
            for (int s = 0; s < seats; s++)
            {
                int better = 0;
                for (int o = 0; o < seats; o++) if (o != s && Compare(o, s) < 0) better++;
                ranks[s] = (byte)(better + 1);
            }
            Say(ClashEvent.End, current, ClashCard.None, why);
        }

        int Compare(int a, int b)
        {
            if (away[a] || away[b]) return away[a].CompareTo(away[b]);
            int byPoints = Sum(a).CompareTo(Sum(b));
            return byPoints != 0 ? byPoints : hands[a].Count.CompareTo(hands[b].Count);
        }

        int Sum(int seat) { int sum = 0; foreach (byte c in hands[seat]) sum += ClashCard.Points(c); return sum; }

        /// <summary>The seat that won, or -1 when the first place is shared.</summary>
        public int Winner
        {
            get
            {
                int won = -1;
                if (!over || reason == NoContest) return -1;
                for (int s = 0; s < seats; s++) if (ranks[s] == 1) { if (won >= 0) return -1; won = s; }
                return won;
            }
        }
    }

    public struct ClashMove
    {
        public const byte Play = 1, Draw = 2, Pass = 3;
        public byte what, card, color;
        public ClashMove(byte what, int card = ClashCard.None, int color = ClashCard.NoColor) { this.what = what; this.card = (byte)card; this.color = (byte)color; }
        public bool Do(CardClashGame g, int seat) => what == Play ? g.Play(seat, card, color) : what == Draw ? g.Draw(seat) : g.Pass(seat);
    }

    /// <summary>The computer player. It is given a seat's view, never the table, so it cannot know a hidden card.</summary>
    public static class CardClashAi
    {
        public static readonly string[] Levels = { "Beginner", "Easy", "Medium", "Hard", "Expert" };
        static readonly float[] Fastest = { .9f, .8f, .7f, .6f, .5f }, Slowest = { 2.2f, 1.8f, 1.6f, 1.5f, 1.4f };
        public static float Delay(int level, Dice dice) => Fastest[level] + (Slowest[level] - Fastest[level]) * dice.Unit();

        public static ClashMove Choose(ClashView v, int level, Dice dice)
        {
            var can = Moves(v);
            if (can.Count == 1) return can[0];
            if (level == 0) return can[dice.Below(can.Count)];
            if (level == 4 && v.matchLeft > 1f) return Look(v, can, dice);
            float bestValue = float.MinValue;
            ClashMove best = can[0];
            foreach (var m in can)
            {
                float value = Value(v, m, level) + dice.Unit() * (level == 1 ? 6f : level == 2 ? 2f : .2f);
                if (value > bestValue) { bestValue = value; best = m; }
            }
            return best;
        }

        static List<ClashMove> Moves(ClashView v)
        {
            var can = new List<ClashMove>();
            foreach (byte c in v.hand)
            {
                if (!v.Fits(c)) continue;
                if (ClashCard.Kind(c) == ClashCard.Prism) for (int k = 0; k < 4; k++) can.Add(new ClashMove(ClashMove.Play, c, k));
                else can.Add(new ClashMove(ClashMove.Play, c));
            }
            if (v.drawn != ClashCard.None) can.Add(new ClashMove(ClashMove.Pass));
            else if (can.Count == 0) can.Add(new ClashMove(v.canDraw ? ClashMove.Draw : ClashMove.Pass));
            return can;
        }

        static float Value(ClashView v, ClashMove m, int level)
        {
            if (m.what != ClashMove.Play) return -5f;
            int kind = ClashCard.Kind(m.card), color = kind == ClashCard.Prism ? m.color : ClashCard.Color(m.card);
            if (v.hand.Count == 1) return 1000f;
            float value = ClashCard.Points(m.card) * (v.matchLeft < 40f ? 1.2f : .45f);
            // How much of the hand could follow this card.
            int follow = 0;
            foreach (byte c in v.hand) if (c != m.card && ClashCard.Fits(c, m.card, color, false, ClashCard.None)) follow++;
            value += follow * (level >= 2 ? 2.2f : .8f);
            if (kind == ClashCard.Prism) value -= v.hand.Count > 3 && v.matchLeft > 40f ? 14f : 4f;
            if (level < 2) return value - (kind == ClashCard.Number ? 0 : 3f);
            int next = v.me;
            do next = (next + 1) % v.seats; while (v.away[next] && next != v.me);
            float pressure = Math.Max(0, 6 - v.counts[next]);
            if (kind == ClashCard.Pulse) value += v.shield[next] ? -4f : 2f + pressure * (level >= 3 ? 2.5f : 1.2f);
            if (kind == ClashCard.Lock) value += level >= 3 ? pressure * 1.6f : 1f;
            if (kind == ClashCard.Shield) value += v.hand.Count <= 3 ? 3f : 1f;
            return value;
        }

        /// <summary>Expert: deals the unseen cards at random a number of times and plays each hand out.</summary>
        static ClashMove Look(ClashView v, List<ClashMove> can, Dice dice)
        {
            const int Deals = 28, MostTurns = 60;
            var sum = new float[can.Count];
            for (int d = 0; d < Deals; d++)
            {
                ulong deal = (ulong)dice.Below(int.MaxValue);
                for (int i = 0; i < can.Count; i++)
                {
                    var g = CardClashGame.Guess(v, new Dice(deal));
                    var quick = new Dice(deal + 1);
                    can[i].Do(g, v.me);
                    for (int t = 0; t < MostTurns && !g.over; t++)
                    {
                        int seat = g.current;
                        var view = g.View(seat);
                        var moves = Moves(view);
                        var move = moves[0];
                        float best = float.MinValue;
                        if (moves.Count > 1)
                            foreach (var m in moves) { float value = Value(view, m, 2) + quick.Unit() * 4f; if (value > best) { best = value; move = m; } }
                        move.Do(g, seat);
                        g.Advance(1.6f);
                    }
                    int mine = 0, least = int.MaxValue;
                    for (int s = 0; s < g.seats; s++)
                    {
                        int points = 0;
                        foreach (byte c in g.hands[s]) points += ClashCard.Points(c);
                        if (s == v.me) mine = points; else if (!g.away[s]) least = Math.Min(least, points);
                    }
                    sum[i] += (mine < least ? 100f : 0f) + (least - mine) * .4f;
                }
            }
            int pick = 0;
            for (int i = 1; i < can.Count; i++) if (sum[i] + Value(v, can[i], 3) * .02f > sum[pick] + Value(v, can[pick], 3) * .02f) pick = i;
            return can[pick];
        }
    }
}

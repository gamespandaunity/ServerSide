using System;
using System.Collections.Generic;
using System.IO;

namespace GamesPanda.MiniGames
{
    /// <summary>
    /// An online match of one of the four new games as the match server runs it, in plain C#. Players send small inputs;
    /// everything that happens becomes an entry of <see cref="log"/>, and the seed plus that log is the whole match: a
    /// phone plays the entries with the same rules, and one that comes back gets the log from the start. Seat 0 is the
    /// creator, seat 1 the joiner. The same file is in the app and in the match server: change both together.
    /// </summary>
    public abstract class OnlineMatch
    {
        public const int Dots = 0, Soccer = 1, Bubble = 2, Bomb = 3;
        /// <summary>Seconds from both phones being ready to the first move: the phones count 3-2-1 in it.</summary>
        public const float Lead = 2.6f;
        /// <summary>How much longer than the player's own clock the server waits for a move that is on its way.</summary>
        public const float Grace = 1.5f;

        public readonly int kind, seed;
        public readonly List<byte[]> log = new List<byte[]>();
        public Action<byte[]> said;
        /// <summary>Seconds of play; stands still while a player is away. Negative during the count-down.</summary>
        public float clock = -Lead;
        public bool over;
        public int winner = -1;                     // the seat, or -1 for a draw
        public string why = "";
        public readonly int[] score = new int[2];

        protected OnlineMatch(int kind, int seed) { this.kind = kind; this.seed = seed; }

        public static OnlineMatch Make(int kind, int seed, byte option0, byte option1)
        {
            switch (kind)
            {
                case Dots: return new OnlineDots(seed);
                case Soccer: return new OnlineSoccer(seed, option0, option1);
                case Bubble: return new OnlineBubble(seed);
                case Bomb: return new OnlineBomb(seed);
                default: return null;
            }
        }

        /// <summary>What a player did. Anything not allowed now is dropped.</summary>
        public void Input(int seat, byte[] data)
        {
            if (over || clock < 0 || seat < 0 || seat > 1 || data == null || data.Length == 0 || data.Length > 32) return;
            Take(seat, data);
        }

        public void Advance(float dt)
        {
            if (over) return;
            clock += dt;
            if (clock >= 0) Run(dt);
        }

        /// <summary>The match server's own time runs out (a long Panda Soccer match): the score decides.</summary>
        public void TimeUp() { if (!over) End(score[0].CompareTo(score[1]), "Time is up"); }

        /// <summary>Seconds left of the turn, for a phone that comes back.</summary>
        public virtual float TurnLeft => 0;

        /// <summary>A phone has (re)joined: nothing it held down before counts any more.</summary>
        public virtual void Joined(int seat) { }

        protected abstract void Take(int seat, byte[] data);
        protected abstract void Run(float dt);
        protected void Say(byte[] entry) { log.Add(entry); said?.Invoke(entry); }
        protected void End(int compare, string reason) { over = true; winner = compare > 0 ? 0 : compare < 0 ? 1 : -1; why = reason; }
        protected static byte[] Pack(Action<BinaryWriter> write)
        {
            using (var m = new MemoryStream())
            {
                var w = new BinaryWriter(m);
                write(w);
                w.Flush();
                return m.ToArray();
            }
        }
    }

    /// <summary>In: [line, lines drawn so far]. Log: [line].</summary>
    public sealed class OnlineDots : OnlineMatch
    {
        public const float TurnSeconds = 20f;
        public const int Size = 5;
        readonly DotsBoxesGame game;
        readonly Random random;
        readonly List<int> closed = new List<int>();
        float turnEnds = TurnSeconds;

        public OnlineDots(int seed) : base(Dots, seed) { game = new DotsBoxesGame(Size, Size, First(seed)); random = new Random(seed ^ 0x2f); }
        public static int First(int seed) => seed & 1;
        public override float TurnLeft => Math.Min(TurnSeconds, Math.Max(0, turnEnds - clock));

        protected override void Take(int seat, byte[] data)
        {
            if (data.Length != 2 || seat != game.turn || data[1] != game.drawn) return;
            Draw(data[0]);
        }

        protected override void Run(float dt) { if (clock > turnEnds + Grace) Draw(game.Think(0, random)); }     // out of time: any line

        void Draw(int line)
        {
            if (!game.Draw(line, closed)) return;
            turnEnds = clock + TurnSeconds + .2f + .12f * closed.Count;
            score[0] = game.score[0];
            score[1] = game.score[1];
            Say(new[] { (byte)line });
            if (game.Over) End(score[0].CompareTo(score[1]), "Board full");
        }
    }

    /// <summary>In: [disc 0-4 of the own side, x, y, power as floats, shots so far]. Log: a <see cref="Turn"/>.</summary>
    public sealed class OnlineSoccer : OnlineMatch
    {
        public const float TurnSeconds = 20f, GoalPause = 1.6f;
        public const int GoalsToWin = 2, MostShots = 100, MostSteps = 120 * 25;

        /// <summary>A flick with where everything came to rest, or (disc -1) a turn that ran out.</summary>
        public sealed class Turn
        {
            public int disc = -1, goal = -1, steps, score0, score1;
            public float dx, dy, power;
            public readonly float[] x = new float[SoccerGame.Bodies], y = new float[SoccerGame.Bodies];

            public byte[] Write() => Pack(w =>
            {
                w.Write((sbyte)disc);
                if (disc < 0) return;
                w.Write((sbyte)goal); w.Write((ushort)steps); w.Write((byte)score0); w.Write((byte)score1);
                w.Write(dx); w.Write(dy); w.Write(power);
                for (int i = 0; i < SoccerGame.Bodies; i++) { w.Write(x[i]); w.Write(y[i]); }
            });

            public static Turn Read(byte[] data)
            {
                var r = new BinaryReader(new MemoryStream(data));
                var t = new Turn { disc = r.ReadSByte() };
                if (t.disc < 0) return t;
                t.goal = r.ReadSByte(); t.steps = r.ReadUInt16(); t.score0 = r.ReadByte(); t.score1 = r.ReadByte();
                t.dx = r.ReadSingle(); t.dy = r.ReadSingle(); t.power = r.ReadSingle();
                for (int i = 0; i < SoccerGame.Bodies; i++) { t.x[i] = r.ReadSingle(); t.y[i] = r.ReadSingle(); }
                return t;
            }
        }

        readonly SoccerGame game;
        float turnStarts, turnEnds = TurnSeconds;
        int shots, turns;

        public OnlineSoccer(int seed, int formation0, int formation1) : base(Soccer, seed) { game = new SoccerGame(formation0, formation1, First(seed)); }
        public static int First(int seed) => seed & 1;
        public override float TurnLeft => Math.Min(TurnSeconds, Math.Max(0, turnEnds - clock));

        public static byte[] Flick(int disc, float dx, float dy, float power, int turns) =>
            Pack(w => { w.Write((byte)disc); w.Write(dx); w.Write(dy); w.Write(power); w.Write((byte)turns); });

        protected override void Take(int seat, byte[] data)
        {
            if (data.Length != 14 || seat != game.turn || clock < turnStarts - .5f || data[13] != (byte)turns) return;
            var r = new BinaryReader(new MemoryStream(data));
            int disc = r.ReadByte();
            float dx = r.ReadSingle(), dy = r.ReadSingle(), power = r.ReadSingle();
            if (disc >= SoccerGame.Discs || !(Math.Abs(dx) < 1000) || !(Math.Abs(dy) < 1000) || float.IsNaN(power)) return;
            var t = new Turn { disc = seat * SoccerGame.Discs + disc, dx = dx, dy = dy, power = power };
            if (!game.Flick(t.disc, dx, dy, power)) return;
            while (game.Moving && game.goal < 0 && t.steps < MostSteps) { game.Advance(); t.steps++; }
            t.goal = game.goal;
            Array.Copy(game.x, t.x, SoccerGame.Bodies);
            Array.Copy(game.y, t.y, SoccerGame.Bodies);
            for (int i = 0; i < SoccerGame.Bodies; i++) game.vx[i] = game.vy[i] = 0;
            t.score0 = score[0] = game.score[0];
            t.score1 = score[1] = game.score[1];
            shots++;
            turns++;
            turnStarts = clock + t.steps * SoccerGame.Step + (t.goal >= 0 ? GoalPause : 0);
            turnEnds = turnStarts + TurnSeconds;
            Say(t.Write());
            if (t.goal >= 0 && score[t.goal] >= GoalsToWin) { End(t.goal == 0 ? 1 : -1, "Goals"); return; }
            if (t.goal >= 0) game.KickOff(1 - t.goal);
            if (shots >= MostShots) End(score[0].CompareTo(score[1]), MostShots + " shots played");
        }

        protected override void Run(float dt)
        {
            if (clock <= turnEnds + Grace) return;
            game.turn = 1 - game.turn;
            turns++;
            turnStarts = clock;
            turnEnds = clock + TurnSeconds;
            Say(new Turn().Write());
        }
    }

    /// <summary>In: [angle low, angle high] or [1] for a swap. Log: [seat, 1] swap; [seat, 0, angle low, high, row, col].</summary>
    public sealed class OnlineBubble : OnlineMatch
    {
        public readonly BubbleMatch match;
        public readonly BubbleBoard[] boards = new BubbleBoard[2];
        readonly Queue<byte[]>[] waiting = { new Queue<byte[]>(), new Queue<byte[]>() };
        readonly BubbleShot[] flying = new BubbleShot[2];
        readonly float[] lands = new float[2], ready = new float[2];

        public OnlineBubble(int seed) : base(Bubble, seed)
        {
            match = new BubbleMatch(seed);
            for (int i = 0; i < 2; i++) boards[i] = new BubbleBoard(match);
        }

        protected override void Take(int seat, byte[] data)
        {
            if (data.Length <= 2 && waiting[seat].Count < 6) waiting[seat].Enqueue(data);
        }

        protected override void Run(float dt)
        {
            for (int s = 0; s < 2; s++) Side(s);
            score[0] = boards[0].score;
            score[1] = boards[1].score;
            bool cleared = boards[0].Done && boards[1].Done;
            if (clock >= BubbleMatch.Seconds || cleared) End(BubbleMatch.Compare(boards[0], boards[1]), cleared ? "All battlefields cleared" : "Time is up");
        }

        void Side(int s)
        {
            var b = boards[s];
            if (flying[s] != null)
            {
                if (clock < lands[s] || lands[s] >= BubbleMatch.Seconds) return;     // the clock ends it in flight: no points
                var shot = flying[s];
                flying[s] = null;
                b.Land(shot);
                ready[s] = Math.Max(ready[s], lands[s] + (shot.cleared || shot.failed ? .75f : .1f));
                if (shot.cleared || shot.failed) b.Next(shot.cleared);
            }
            while (flying[s] == null && !b.Done && waiting[s].Count > 0)
            {
                byte[] d = waiting[s].Peek();
                if (d.Length == 1)
                {
                    waiting[s].Dequeue();
                    if (b.Swap()) Say(new[] { (byte)s, (byte)1 });
                    continue;
                }
                if (clock < ready[s] - .1f) return;     // the network brought two shots close together: the second waits
                waiting[s].Dequeue();
                int angle = (short)(d[0] | d[1] << 8);
                if (angle < -750 || angle > 750) continue;
                var shot = flying[s] = b.Trace(angle);
                lands[s] = clock + shot.seconds;
                ready[s] = clock + .5f;
                Say(new[] { (byte)s, (byte)0, d[0], d[1], (byte)(sbyte)shot.row, (byte)(sbyte)shot.col });
            }
        }
    }

    /// <summary>In: [direction 0-4, 1 to drop a bomb]. Log, one entry a tick: both players' inputs, seat 0 in the low four
    /// bits (direction + 8 for a bomb), and every 100th tick a check sum the phones compare.</summary>
    public sealed class OnlineBomb : OnlineMatch
    {
        public readonly BombGame game;
        readonly int[] want = new int[2];
        readonly bool[] place = new bool[2];
        float spare;

        public OnlineBomb(int seed) : base(Bomb, seed) { game = Game(seed); }
        public static BombGame Game(int seed) => new BombGame((seed & int.MaxValue) % 20, seed, false);

        public override void Joined(int seat) { want[seat] = 0; place[seat] = false; }

        protected override void Take(int seat, byte[] data)
        {
            if (data.Length != 2 || data[0] > 4) return;
            want[seat] = data[0];
            place[seat] |= data[1] == 1;
        }

        protected override void Run(float dt)
        {
            for (spare += dt; spare >= 1f / BombGame.TickRate && !over; spare -= 1f / BombGame.TickRate)
            {
                byte both = 0;
                for (int s = 0; s < 2; s++) { both |= (byte)((want[s] | (place[s] ? 8 : 0)) << s * 4); place[s] = false; }
                Step(game, both);
                if (game.tick % 100 == 0) { int c = Check(game); Say(new[] { both, (byte)c, (byte)(c >> 8), (byte)(c >> 16), (byte)(c >> 24) }); }
                else Say(new[] { both });
                score[0] = game.players[0].score;
                score[1] = game.players[1].score;
                if (!game.over) continue;
                int better = game.survivor >= 0 ? game.survivor == 0 ? 1 : -1 : score[0].CompareTo(score[1]);
                End(better, game.survivor >= 0 ? "Last panda standing" : game.EnemiesLeft == 0 ? "All enemies beaten" : "Time is up");
            }
        }

        public static void Step(BombGame game, byte both)
        {
            for (int s = 0; s < 2; s++)
            {
                game.players[s].want = both >> s * 4 & 7;
                game.players[s].place = (both >> s * 4 & 8) != 0;
            }
            game.Tick();
        }

        /// <summary>False: this phone's round is no longer the server's.</summary>
        public static bool Same(BombGame game, byte[] entry) =>
            entry.Length < 5 || Check(game) == (entry[1] | entry[2] << 8 | entry[3] << 16 | entry[4] << 24);

        static int Check(BombGame game)
        {
            unchecked
            {
                int h = game.tick;
                foreach (var p in game.players) h = ((h * 31 + p.x) * 31 + p.y) * 31 + p.score * 7 + p.lives;
                foreach (var e in game.enemies) h = ((h * 31 + e.x) * 31 + e.y) * 31 + e.hp;
                return h;
            }
        }
    }
}

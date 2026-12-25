using System;

namespace GamesPanda.MiniGames
{
    /// <summary>
    /// Panda Soccer's pitch in plain C# (the match server can run the same code): five discs a side and a ball that slide,
    /// bump and stop. Players take turns flicking one of their own discs. x runs along the pitch (side 0 attacks +x),
    /// y across it. Bodies 0-4 are side 0, 5-9 side 1, 10 the ball.
    /// </summary>
    public sealed class SoccerGame
    {
        public const int Discs = 5, Ball = 10, Bodies = 11;
        public const float HalfLength = 8f, HalfWidth = 4.7f, GoalHalf = 1.55f, GoalDepth = 1.1f, DiscRadius = .6f, BallRadius = .33f;
        public const float MaxSpeed = 15.5f, Step = 1f / 120f;
        const float Drag = .85f, Friction = 2.1f, Bounce = .9f, WallBounce = .78f, PostRadius = .1f;

        public static readonly string[] FormationNames = { "2-2", "1-2-1", "3-1", "1-3", "2-1-1" };
        // Own half, x from the own goal line (0) to the middle (1), y across (-1..1); the first is the keeper.
        static readonly float[][] Formations =
        {
            new[] { .07f, 0f, .42f, -.5f, .42f, .5f, .80f, -.32f, .80f, .32f },
            new[] { .07f, 0f, .34f, 0f, .56f, -.6f, .56f, .6f, .82f, .0f },
            new[] { .07f, 0f, .40f, -.62f, .36f, 0f, .40f, .62f, .80f, 0f },
            new[] { .07f, 0f, .38f, 0f, .76f, -.6f, .74f, 0f, .76f, .6f },
            new[] { .07f, 0f, .36f, -.45f, .36f, .45f, .58f, 0f, .82f, .12f },
        };

        public readonly float[] x = new float[Bodies], y = new float[Bodies], vx = new float[Bodies], vy = new float[Bodies];
        public readonly int[] score = new int[2], formation = new int[2];
        public int turn, goal = -1;                 // goal: the side that has just scored, until the next kick-off
        /// <summary>What was hit in the last step, for sounds: 1 disc, 2 ball, 4 wall or post; and how hard.</summary>
        public int hits;
        public float hardest;

        public SoccerGame() { }
        public SoccerGame(int formation0, int formation1, int first) { formation[0] = formation0; formation[1] = formation1; KickOff(first); }

        public static float Radius(int body) => body == Ball ? BallRadius : DiscRadius;

        public void KickOff(int first)
        {
            turn = first;
            goal = -1;
            for (int side = 0; side < 2; side++)
            {
                float[] f = Formations[formation[side] % Formations.Length];
                float s = side == 0 ? 1 : -1;
                for (int i = 0; i < Discs; i++)
                {
                    x[side * Discs + i] = s * (-HalfLength + .35f + f[i * 2] * (HalfLength - 1f));
                    y[side * Discs + i] = s * f[i * 2 + 1] * (HalfWidth - .8f);
                }
            }
            x[Ball] = y[Ball] = 0;
            for (int i = 0; i < Bodies; i++) vx[i] = vy[i] = 0;
        }

        public SoccerGame Copy()
        {
            var g = new SoccerGame { turn = turn, goal = goal };
            Array.Copy(x, g.x, Bodies); Array.Copy(y, g.y, Bodies); Array.Copy(vx, g.vx, Bodies); Array.Copy(vy, g.vy, Bodies);
            Array.Copy(score, g.score, 2); Array.Copy(formation, g.formation, 2);
            return g;
        }

        public bool Moving
        {
            get
            {
                for (int i = 0; i < Bodies; i++) if (vx[i] != 0 || vy[i] != 0) return true;
                return false;
            }
        }

        /// <summary>Flicks a disc of the side on turn; power 0..1. False = not allowed now.</summary>
        public bool Flick(int disc, float dx, float dy, float power)
        {
            if (Moving || goal >= 0 || disc < 0 || disc >= Ball || disc / Discs != turn) return false;
            float length = (float)Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-4f || float.IsNaN(length)) return false;
            power = power < .05f ? .05f : power > 1f ? 1f : power;
            vx[disc] = dx / length * power * MaxSpeed;
            vy[disc] = dy / length * power * MaxSpeed;
            turn = 1 - turn;
            return true;
        }

        public void Advance(float dt = Step)
        {
            hits = 0;
            hardest = 0;
            for (int i = 0; i < Bodies; i++)
            {
                if (vx[i] == 0 && vy[i] == 0) continue;
                x[i] += vx[i] * dt;
                y[i] += vy[i] * dt;
                float speed = (float)Math.Sqrt(vx[i] * vx[i] + vy[i] * vy[i]);
                float slower = speed - (speed * Drag + (i == Ball ? Friction * .75f : Friction)) * dt;
                if (slower <= .02f) vx[i] = vy[i] = 0; else { vx[i] *= slower / speed; vy[i] *= slower / speed; }
                Walls(i);
            }
            for (int i = 0; i < Bodies; i++)
                for (int j = i + 1; j < Bodies; j++)
                    if (vx[i] != 0 || vy[i] != 0 || vx[j] != 0 || vy[j] != 0) Pair(i, j);
            if (goal < 0 && Math.Abs(x[Ball]) > HalfLength + BallRadius)
            {
                goal = x[Ball] > 0 ? 0 : 1;
                score[goal]++;
            }
        }

        void Hit(int what, float speed) { hits |= what; if (speed > hardest) hardest = speed; }

        void Walls(int i)
        {
            float r = Radius(i);
            bool mouth = i == Ball && Math.Abs(y[i]) < GoalHalf;
            float w = Math.Abs(x[i]) > HalfLength && i == Ball ? GoalHalf : HalfWidth;
            if (y[i] > w - r && vy[i] > 0) { y[i] = w - r; Hit(4, vy[i]); vy[i] *= -WallBounce; }
            if (y[i] < -w + r && vy[i] < 0) { y[i] = -w + r; Hit(4, -vy[i]); vy[i] *= -WallBounce; }
            float end = mouth ? HalfLength + GoalDepth : HalfLength;
            float back = mouth ? .15f : WallBounce;
            if (Math.Abs(x[i]) <= HalfLength || mouth)
            {
                if (x[i] > end - r && vx[i] > 0) { x[i] = end - r; Hit(4, vx[i]); vx[i] *= -back; }
                if (x[i] < -end + r && vx[i] < 0) { x[i] = -end + r; Hit(4, -vx[i]); vx[i] *= -back; }
            }
            if (i != Ball || Math.Abs(x[i]) < HalfLength - 1f) return;
            for (int s = -1; s <= 1; s += 2)
            {
                float dx = x[i] - Math.Sign(x[i]) * HalfLength, dy = y[i] - s * GoalHalf, d = (float)Math.Sqrt(dx * dx + dy * dy), touch = r + PostRadius;
                if (d >= touch || d < 1e-5f) continue;
                dx /= d; dy /= d;
                x[i] += dx * (touch - d); y[i] += dy * (touch - d);
                float into = vx[i] * dx + vy[i] * dy;
                if (into < 0) { vx[i] -= (1 + WallBounce) * into * dx; vy[i] -= (1 + WallBounce) * into * dy; Hit(4, -into); }
            }
        }

        void Pair(int i, int j)
        {
            float dx = x[j] - x[i], dy = y[j] - y[i], touch = Radius(i) + Radius(j), d2 = dx * dx + dy * dy;
            if (d2 >= touch * touch) return;
            float d = (float)Math.Sqrt(d2);
            if (d < 1e-5f) { dx = 1; dy = 0; d = 1; } else { dx /= d; dy /= d; }
            float mi = i == Ball ? 1f : 2.4f, mj = j == Ball ? 1f : 2.4f, sum = mi + mj, over = touch - (float)Math.Sqrt(d2);
            x[i] -= dx * over * mj / sum; y[i] -= dy * over * mj / sum;
            x[j] += dx * over * mi / sum; y[j] += dy * over * mi / sum;
            float into = (vx[i] - vx[j]) * dx + (vy[i] - vy[j]) * dy;
            if (into <= 0) return;
            float push = (1 + Bounce) * into / (1 / mi + 1 / mj);
            vx[i] -= push / mi * dx; vy[i] -= push / mi * dy;
            vx[j] += push / mj * dx; vy[j] += push / mj * dy;
            Hit(j == Ball ? 2 : 1, into);
        }
    }

    /// <summary>The AI of Panda Soccer: tries shots on a copy of the pitch, a few per call, and keeps the best one.
    /// Level 0 easy, 1 medium, 2 hard: more shots tried and a steadier hand.</summary>
    public sealed class SoccerAi
    {
        readonly SoccerGame game;
        readonly int side, level, tries;
        readonly Random random;
        int done;
        float best = float.NegativeInfinity;
        public int disc;
        public float dx, dy, power;

        public SoccerAi(SoccerGame game, int level, Random random)
        {
            this.game = game; this.level = level; this.random = random;
            side = game.turn;
            tries = level == 0 ? 10 : level == 1 ? 34 : 80;
            disc = side * SoccerGame.Discs; dx = side == 0 ? 1 : -1; power = .5f;
        }

        float Range(float a, float b) => a + (float)random.NextDouble() * (b - a);

        /// <summary>Tries a few shots; true when it has decided.</summary>
        public bool Think(int count)
        {
            for (; count > 0 && done < tries; count--, done++) Try();
            if (done < tries) return false;
            float shaky = (level == 0 ? .16f : level == 1 ? .06f : .018f) * (float)(random.NextDouble() + random.NextDouble() - 1);
            float c = (float)Math.Cos(shaky), s = (float)Math.Sin(shaky), nx = dx * c - dy * s;
            dy = dx * s + dy * c;
            dx = nx;
            return true;
        }

        void Try()
        {
            float ahead = side == 0 ? 1 : -1;
            int d = side * SoccerGame.Discs + random.Next(SoccerGame.Discs);
            float bx = game.x[SoccerGame.Ball], by = game.y[SoccerGame.Ball];
            // Send the ball at a point in the goal (sometimes off a side wall), or just hit it hard.
            float tx = ahead * (SoccerGame.HalfLength + .4f), ty = Range(-1.2f, 1.2f);
            if (random.Next(4) == 0) ty = Math.Sign(Range(-1, 1)) * (2 * (SoccerGame.HalfWidth - SoccerGame.BallRadius)) - ty;
            float gx = tx - bx, gy = ty - by, g = (float)Math.Sqrt(gx * gx + gy * gy);
            float reach = SoccerGame.DiscRadius + SoccerGame.BallRadius;
            float ax = bx - gx / g * reach - game.x[d], ay = by - gy / g * reach - game.y[d];
            float p = Range(.35f, 1f);
            var g2 = game.Copy();
            if (!g2.Flick(d, ax, ay, p)) return;
            for (int i = 0; i < 260 && g2.goal < 0 && g2.Moving; i++) g2.Advance(1f / 75f);
            float value;
            if (g2.goal == side) value = 1000 - p * 10;
            else if (g2.goal >= 0) value = -1000;
            else
            {
                float x = g2.x[SoccerGame.Ball] * ahead, y = g2.y[SoccerGame.Ball];
                value = x * 6 - Math.Abs(y) * (x > 0 ? 2 : -1);
                int o = (1 - side) * SoccerGame.Discs;
                for (int i = 0; i < SoccerGame.Discs; i++)      // a rival disc behind the ball has a shot at our goal
                {
                    float rx = (g2.x[o + i] - g2.x[SoccerGame.Ball]) * ahead, ry = Math.Abs(g2.y[o + i] - g2.y[SoccerGame.Ball]);
                    if (rx > 0 && ry < rx) value -= 5f / (1 + rx * .4f);
                }
            }
            if (value <= best) return;
            best = value; disc = d; dx = ax; dy = ay; power = p;
        }
    }
}

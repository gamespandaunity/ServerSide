using NUnit.Framework;

namespace LudoGame.Tests
{
    public class LudoAiTests
    {
        static LudoServerBoard Board(int[] ai, int[] other)
        {
            var b = new LudoServerBoard(0, 1);
            ai.CopyTo(b.Pos[0], 0);
            other.CopyTo(b.Pos[1], 0);
            return b;
        }

        [Test]
        public void LeavesTheYardWithASix() =>
            Assert.AreEqual(1, LudoAi.Choose(Board(new[] { 10, -1, -1, -1 }, new[] { -1, -1, -1, -1 }), 0, 6, AiSeat.Skill.Hard));

        [Test]
        public void CapturesBeforeItMovesTheLeader() =>
            // Player 1's square 33 is player 0's square 7 (offset 26).
            Assert.AreEqual(1, LudoAi.Choose(Board(new[] { 30, 4, -1, -1 }, new[] { 33, -1, -1, -1 }), 0, 3, AiSeat.Skill.Hard));

        [Test]
        public void TakesATokenHome()
        {
            var b = Board(new[] { 20, 53, -1, -1 }, new[] { -1, -1, -1, -1 });
            b.CanEnterHome[0] = true;
            Assert.AreEqual(1, LudoAi.Choose(b, 0, 3, AiSeat.Skill.Hard));
        }

        [Test]
        public void NoLegalMoveIsMinusOne() =>
            Assert.AreEqual(-1, LudoAi.Choose(Board(new[] { -1, -1, -1, -1 }, new[] { -1, -1, -1, -1 }), 0, 3, AiSeat.Skill.Hard));

        // Token 0 would land on square 12, one roll ahead of the opponent on player 0's square 10 (its own 36).
        [TestCase(AiSeat.Skill.Hard, 1)]
        [TestCase(AiSeat.Skill.Normal, 0)]
        public void OnlyHardSeesDanger(AiSeat.Skill level, int token) =>
            Assert.AreEqual(token, LudoAi.Choose(Board(new[] { 9, 1, -1, -1 }, new[] { 36, -1, -1, -1 }), 0, 3, level));

        const string Seats = "[{\"seat\":0,\"user_id\":\"9\",\"public_id\":\"RXPE8QVSYS\",\"name\":\"A\",\"is_ai\":false}," +
                             "{\"seat\":1,\"user_id\":\"900012345\",\"public_id\":\"k7pq2m9xrt\",\"name\":\"B\",\"is_ai\":true}]";

        [TestCase(Seats, 1, "K7PQ2M9XRT")]
        [TestCase(Seats, 0, "RXPE8QVSYS")]
        [TestCase(null, 1, "ai")]
        [TestCase("[{\"seat\":1}]", 1, "ai")]
        public void TheAisIdComesFromSeatsJson(string json, int seat, string id) => Assert.AreEqual(id, AiSeat.PublicId(json, seat));

        [TestCase("EASY", AiSeat.Skill.Easy)]
        [TestCase("HARD", AiSeat.Skill.Hard)]
        [TestCase("NORMAL", AiSeat.Skill.Normal)]
        [TestCase(null, AiSeat.Skill.Normal)]
        [TestCase("7", AiSeat.Skill.Normal)]
        public void LevelsAreRead(string value, AiSeat.Skill level) => Assert.AreEqual(level, AiSeat.ParseLevel(value));

        [Test]
        public void EveryChoiceIsLegal([Values] AiSeat.Skill level)
        {
            for (int seed = 1; seed <= 200; seed++) Play(seed, level, level);
        }

        // Same dice rules for both, so a better choice of token is all that can tell them apart.
        [Test]
        public void AHigherLevelWinsMore()
        {
            Assert.Greater(Lead(AiSeat.Skill.Normal, AiSeat.Skill.Easy), 50, "Normal against Easy");
            Assert.Greater(Lead(AiSeat.Skill.Hard, AiSeat.Skill.Easy), 50, "Hard against Easy");
            Assert.Greater(Lead(AiSeat.Skill.Hard, AiSeat.Skill.Normal), 0, "Hard against Normal");
        }

        /// <summary>Games won minus lost by <paramref name="a"/> in 1000, each starting half of them.</summary>
        static int Lead(AiSeat.Skill a, AiSeat.Skill b)
        {
            int lead = 0;
            for (int seed = 1; seed <= 500; seed++) lead += Play(seed, a, b) - Play(seed, b, a);
            return lead;
        }

        /// <summary>1 = player 0 won, -1 = player 1, 0 = nobody: without a capture no token may go home, so two players
        /// can both be stuck (in a match the clock decides).</summary>
        static int Play(int seed, AiSeat.Skill level0, AiSeat.Skill level1)
        {
            var b = new LudoServerBoard(0, seed);
            for (int roll = 0; roll < 2000; roll++)
            {
                int pl = b.Turn, steps = b.Roll(pl), pawn = LudoAi.Choose(b, pl, steps, pl == 0 ? level0 : level1);
                if (pawn < 0)
                {
                    Assert.IsEmpty(b.LegalPawns(pl, steps));
                    b.Turn = 1 - pl;
                    continue;
                }
                Assert.IsTrue(b.CanMove(pl, pawn, steps), $"seed {seed} roll {roll}");
                var r = b.Apply(pl, pawn, steps);
                if (r.Won) return pl == 0 ? 1 : -1;
                if (!r.ExtraRoll) b.Turn = 1 - pl;
            }
            return 0;
        }
    }
}

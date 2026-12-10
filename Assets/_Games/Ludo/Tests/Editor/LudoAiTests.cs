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
            Assert.AreEqual(1, LudoAi.Choose(Board(new[] { 10, -1, -1, -1 }, new[] { -1, -1, -1, -1 }), 0, 6));

        [Test]
        public void CapturesBeforeItMovesTheLeader() =>
            // Player 1's square 33 is player 0's square 7 (offset 26).
            Assert.AreEqual(1, LudoAi.Choose(Board(new[] { 30, 4, -1, -1 }, new[] { 33, -1, -1, -1 }), 0, 3));

        [Test]
        public void TakesATokenHome()
        {
            var b = Board(new[] { 20, 53, -1, -1 }, new[] { -1, -1, -1, -1 });
            b.CanEnterHome[0] = true;
            Assert.AreEqual(1, LudoAi.Choose(b, 0, 3));
        }

        [Test]
        public void NoLegalMoveIsMinusOne() =>
            Assert.AreEqual(-1, LudoAi.Choose(Board(new[] { -1, -1, -1, -1 }, new[] { -1, -1, -1, -1 }), 0, 3));

        [Test]
        public void EveryChoiceIsLegalAndGamesEnd()
        {
            for (int seed = 1; seed <= 200; seed++)
            {
                var b = new LudoServerBoard(0, seed);
                bool won = false;
                for (int roll = 0; roll < 5000 && !won; roll++)
                {
                    int pl = b.Turn, steps = b.Roll(pl), pawn = LudoAi.Choose(b, pl, steps);
                    if (pawn < 0)
                    {
                        Assert.IsEmpty(b.LegalPawns(pl, steps));
                        b.Turn = 1 - pl;
                        continue;
                    }
                    Assert.IsTrue(b.CanMove(pl, pawn, steps), $"seed {seed} roll {roll}");
                    var r = b.Apply(pl, pawn, steps);
                    won = r.Won;
                    if (!r.ExtraRoll) b.Turn = 1 - pl;
                }
                Assert.IsTrue(won, $"seed {seed}: nobody got home");
            }
        }
    }
}

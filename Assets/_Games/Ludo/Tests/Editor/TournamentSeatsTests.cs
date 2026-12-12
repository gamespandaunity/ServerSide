using NUnit.Framework;

namespace LudoGame.Tests
{
    /// <summary>Who sits where in a 2-player tournament match (staging, 11 Dec: one player ended up on both seats).</summary>
    public class TournamentSeatsTests
    {
        const string A = "CJG8GGWE7C", B = "Q4QP417C5G";
        const string Seats = "[{\"seat\":0,\"public_id\":\"CJG8GGWE7C\",\"is_ai\":false},{\"seat\":1,\"public_id\":\"Q4QP417C5G\",\"is_ai\":false}]";

        [TestCase(Seats, 0, null, A)]
        [TestCase(Seats, 1, "ai", B)]
        [TestCase(null, 0, "cjg8ggwe7c ", A)]
        [TestCase("not json", 1, B, B)]
        [TestCase(null, 1, "ai", "")]
        [TestCase(null, 0, "932998", "")]
        public void SeatIdFromSeatsJsonThenPlayerAB(string seatsJson, int seat, string player, string id)
        {
            if (seatsJson == "not json") UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            Assert.AreEqual(id, TournamentSeats.SeatId(seatsJson, seat, player));
        }

        // Every order of arrival and every hint from the phones; each phone sends its data twice.
        [Test]
        public void TwoPhonesAlwaysTakeTwoSeats([Values] bool named, [Values] bool firstIsA, [Values] bool hintA, [Values] bool hintB)
        {
            string creator = null, joiner = null;
            string s0 = named ? A : "", s1 = named ? B : "";
            string[] order = firstIsA ? new[] { A, B, B, A } : new[] { B, A, A, B };
            foreach (string id in order)
            {
                if (TournamentSeats.IsCreator(id, s0, s1, creator, joiner, id == A ? hintA : hintB)) creator = id;
                else joiner = id;
            }
            Assert.AreNotEqual(creator, joiner);
            Assert.IsNotNull(creator);
            Assert.IsNotNull(joiner);
            if (named) Assert.AreEqual(A, creator);
        }

        [Test]
        public void TurnSecondsFromTheAdminPanel()
        {
            Assert.AreEqual(5f, TournamentSeats.ParseTurnSeconds(null, 5f));
            Assert.AreEqual(5f, TournamentSeats.ParseTurnSeconds("", 5f));
            Assert.AreEqual(5f, TournamentSeats.ParseTurnSeconds("abc", 5f));
            Assert.AreEqual(5f, TournamentSeats.ParseTurnSeconds("0", 5f));
            Assert.AreEqual(8f, TournamentSeats.ParseTurnSeconds("8", 5f));
            Assert.AreEqual(7.5f, TournamentSeats.ParseTurnSeconds("7.5", 5f));
            Assert.AreEqual(3f, TournamentSeats.ParseTurnSeconds("1", 5f));
            Assert.AreEqual(60f, TournamentSeats.ParseTurnSeconds("600", 5f));
        }

        // A game's own setting (doc of 11 Dec, part B 7): its variable first, else GameSettingsJson; 0 = none.
        [TestCase("3", null, "overs", 3)]
        [TestCase(null, "{\"overs\": 5}", "overs", 5)]
        [TestCase("", "{\"boards\": 3}", "boards", 3)]
        [TestCase("7", "{\"overs\": 5}", "overs", 7)]
        [TestCase("abc", "{\"overs\": \"4\"}", "overs", 4)]
        [TestCase("0", "{}", "overs", 0)]
        [TestCase(null, "not json", "overs", 0)]
        [TestCase(null, null, "overs", 0)]
        public void GameSettingFromItsVariableThenTheJson(string variable, string json, string key, int expected)
        {
            Assert.AreEqual(expected, TournamentSeats.ParseSetting(variable, json, key));
        }

        [Test]
        public void NoCasinoCallIsBlockedOutsideATournament()
        {
            // the editor runs no tournament (no Mode / RoundName), so Teen Patti's and Poker's hands settle as always
            Assert.IsFalse(TournamentSeats.BlocksWalletRound("/casinos/handle-rounds"));
            Assert.IsFalse(TournamentSeats.BlocksWalletRound("/tournaments/matches/TRN1/turns"));
            Assert.IsFalse(TournamentSeats.BlocksWalletRound(null));
        }
    }
}

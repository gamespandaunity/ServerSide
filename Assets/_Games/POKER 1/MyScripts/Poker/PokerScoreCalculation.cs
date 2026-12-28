//
using System;
using System.Collections.Generic;
using GamesPanda.Tables;

namespace POKER
{
    /// <summary>
    /// Rank (1 high card ... 9 straight flush, 10 royal flush) and score of a hand. The strength comes from the tables'
    /// <see cref="PokerHand"/>: until 29 Dec 2026 the score here left out the kickers, the second pair and A-2-3-4-5, so a
    /// better hand counted as equal and the first claim took the pot.
    /// </summary>
    public static class PokerScoreCalculation
    {
        public static int Rank;
        /// <summary>The cards that decide between two hands of the same rank, most important first (base 15).</summary>
        public static int Scores;

        const long OneRank = 15L * 15 * 15 * 15 * 15;

        public static void CalculateRankAndScores(CardProperty card1, CardProperty card2, CardProperty card3, CardProperty card4, CardProperty card5)
        {
            Set(PokerHand.Five(new[] { Of(card1), Of(card2), Of(card3), Of(card4), Of(card5) }, out _));
        }

        public static void CalculateRankAndScores(CardProperty card1, CardProperty card2)
        {
            int a = (int)card1.Card, b = (int)card2.Card;
            Rank = a == b ? 2 : 1;
            Scores = Math.Max(a, b) * 15 + Math.Min(a, b);
        }

        public static bool Better(int rank, int scores, int thanRank, int thanScores) =>
            rank != thanRank ? rank > thanRank : scores > thanScores;

        static void Set(long strength)
        {
            Rank = (int)(strength / OneRank);
            Scores = (int)(strength % OneRank);
            if (Rank == (int)PokerHand.Category.StraightFlush && Scores / (15 * 15 * 15 * 15) == 14) Rank = 10;
        }

        static Card Of(CardProperty c) => new Card((int)c.Card, (int)c.Suit);

        // ---- Showdown, from the cards themselves ----------------------------------------------------------------------

        /// <summary>Best hand of a player's two cards and the five on the table. False while any of them is missing.</summary>
        public static bool TryBest(PlayerInfo p, out int rank, out int scores)
        {
            rank = scores = 0;
            var board = PokerCheckWinner.Instance != null ? PokerCheckWinner.Instance.Community_Cards : null;
            if (p == null || p.Hole_Card1 == null || p.Hole_Card2 == null || board == null || board.Length != 5) return false;
            var cards = new List<Card>(7) { Of(p.Hole_Card1), Of(p.Hole_Card2) };
            foreach (var c in board)
            {
                if (c == null) return false;
                cards.Add(Of(c));
            }
            Set(PokerHand.Best(cards));
            rank = Rank;
            scores = Scores;
            return true;
        }

        /// <summary>An online hand that went to the showdown between two players. winner = null: equal hands, the pot is
        /// shared. False when it is not one (a fold, a player who left, cards missing).</summary>
        public static bool TryShowdown(out PlayerInfo winner)
        {
            winner = null;
            var psm = PlayerStateManager.Instance;
            var room = RoomStateManager.Instance;
            if (MatchHandler.isOffline() || psm == null || room == null || psm.PlayingList == null || psm.PlayingList.Count != 2) return false;
            if (room.CurrentRoomState != RoomState.STATE.WaitingForResults) return false;
            PlayerInfo a = psm.PlayingList[0], b = psm.PlayingList[1];
            if (!TryBest(a, out int ra, out int sa) || !TryBest(b, out int rb, out int sb)) return false;
            winner = Better(ra, sa, rb, sb) ? a : Better(rb, sb, ra, sa) ? b : null;
            return true;
        }
    }
}

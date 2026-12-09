using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace BEKStudio{
    public class Constants{

        public static int DEFAULT_COIN = 1000;
        // 10 seconds a turn, the same against the computer and online (owner, 4 Dec 3:33 PM; Raza's list, 2 Dec:
        // turn times halved). It was 20 (24 Nov, Tabish's GP-96) and before that 25.
        public static float PLAY_TIME_FOR_PLAYER = 10;

        public static int ROOM_LONDON_ENTRY_PRICE = 250;
        public static int ROOM_PARIS_ENTRY_PRICE = 500;
        public static int ROOM_BERLIN_ENTRY_PRICE = 1000;

        public static string ADMOB_INTERSTITIAL_ANDROID_ID = "ca-app-pub-3940256099942544/1033173712";
        public static string ADMOB_INTERSTITIAL_IOS_ID = "ca-app-pub-3940256099942544/4411468910";
        public static string ADMOB_REWARDED_ANDROID_ID = "ca-app-pub-3940256099942544/5224354917";
        public static string ADMOB_REWARDED_IOS_ID = "ca-app-pub-3940256099942544/1712485313";

        public static int REWARDED_AD_PRIZE = 250;
    
        public static string SHOP_PACK_1_ID = "coin5000";
        public static string SHOP_PACK_2_ID = "coin10000";
        public static string SHOP_PACK_3_ID = "coin25000";
        public static string SHOP_PACK_4_ID = "coin50000";

        public static int SHOP_PACK_1_COIN = 5000;
        public static int SHOP_PACK_2_COIN = 10000;
        public static int SHOP_PACK_3_COIN = 25000;
        public static int SHOP_PACK_4_COIN = 50000;

    }
}


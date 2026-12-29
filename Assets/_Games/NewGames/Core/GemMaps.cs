namespace GamesPanda.MiniGames
{
    /// <summary>
    /// Gem Battle's 30 battlefields (owner's specification v1.0, 25 Dec 2026; read out of it by script). Rows from the top:
    /// first the ground, then the gems. Goals: a small letter and a number collect that many gems of a colour, a capital one
    /// clears that many cells of a ground, s is points in this battlefield.
    /// Ground: . floor, I ice, L chain, G grass, K key, W wooden box, H reinforced box, T chest, C chocolate, # stone, - hole.
    /// </summary>
    public sealed class GemMap
    {
        public readonly string id, name, level, ground, gems;
        public readonly string[] goals;
        GemMap(string id, string name, string level, string goals, string ground, string gems)
        {
            this.id = id; this.name = name; this.level = level; this.goals = goals.Split(' ');
            this.ground = ground.Replace(" ", ""); this.gems = gems.Replace(" ", "");
        }

        public static readonly GemMap[] All =
        {
            new GemMap("GB01", "Emerald Jungle", "Easy", "b35",
                "........ ........ ........ ........ ........ ........ ........ ........",
                "GROYPYGR GBYYROGB BPGOYGPB OBBGORPR RYYGPYBO YYBPGROB OBRBRGOG OBROBPBY"),
            new GemMap("GB02", "Candy Carnival", "Easy", "r25 y25",
                "........ ........ ........ ........ ........ ........ ........ ........",
                "ROBBGPYO YBPBYYRG GBPGYROP OYBOBPBG BYGYPBOP BBPYBRPR PBPPBBOY OOGOYGBB"),
            new GemMap("GB03", "Egyptian Treasure", "Easy", "g30 o20",
                "........ ........ ........ ........ ........ ........ ........ ........",
                "GPPBOBYB GGBRRYPO ROGRYRYP PYRYYPRG GYRBROGG GRYYGRYO RYYBBRBO ROOPBOGB"),
            new GemMap("GB04", "Crystal Kingdom", "Easy", "p40",
                "........ ........ ........ ........ ........ ........ ........ ........",
                "ROPPYBPR OPGBPBYY OGYPGYPP GGOGOBPO ROORRYGR RGGOPPYO YOGRRGYP BBPORRPY"),
            new GemMap("GB05", "Ocean Reef", "Easy", "y30 b30",
                "........ ........ ........ ........ ........ ........ ........ ........",
                "RGBYOBPG BYRBORGO PPYOYOGB PYPPYPYG BYGOGPBG BGGORBGP RBRGYRBG POOGGPOG"),
            new GemMap("GB06", "Sakura Garden", "Easy", "s1000",
                "........ ........ ........ ........ ........ ........ ........ ........",
                "RPPOBBYY GGYOOPRP YYRPBRYR RRYRPBOG PGRPOBPY OOBBOGPR ORGBRBRR BYBRPBYB"),
            new GemMap("GB07", "Frozen Palace", "Medium", "I8 b20",
                "..I..... ........ I....... .......I I....... ........ .I...II. .....I..",
                "BYBOGPRB BPOBRYYR GOYYOGRP GPOOYYRP OYBOGRGB YYRRGRYP PGBGYOGO BBPPYGOY"),
            new GemMap("GB08", "Pirate Harbour", "Medium", "W8",
                "..W..... ..W....W ........ .W.....W .......W .......W ........ ......W.",
                "YR.GOYGG YB.GPRY. GGRRPOPR R.RYGBY. BOBBGYY. BOYBPPO. PPRGBBOP GGOYPB.R"),
            new GemMap("GB09", "Royal India", "Medium", "L8 r20",
                "........ ..L....L .......L ........ L....... ......LL L......L ........",
                "GPRGGBGO BRYRBRGP RPPYGGYG RYRGRYPY OROOPYPB GYOPROYR BGBGPGGR RPRYYROG"),
            new GemMap("GB10", "Bamboo Sanctuary", "Medium", "G12",
                "G.G..G.. ........ G....... ........ .......G GG...... G.G..G.G ..G.....",
                "OYYGPRYR BRRGPBOR OPYPRRYG ORBGRBGP GGPBPORG YGGYRPYR OOBRPYBR GPYBYRYG"),
            new GemMap("GB11", "Neon Cyber City", "Medium", "K6 r30",
                "..K..... ..K..... K.....K. ........ .K...... ........ ........ ......K.",
                "YOYPOYOP BOPBRBBP PYGYOPOO GPGPYBPR BBRPBPRR RRBGBRYY GYOPYOPR RPBGRPRO"),
            new GemMap("GB12", "Space Odyssey", "Medium", "W7 I6",
                "WI...WWW .I...W.. .I...... ........ ........ ......W. ...I...I .W....I.",
                ".OBGG... GPYBR.BG OYPROGRP YGYGOOBP BGRORYPO GBYYGB.R BPPYOPRB R.YRBOBP"),
            new GemMap("GB13", "Volcano Forge", "Hard", "H8 G8",
                "..G..G.. .G.G...G .......H ........ .H....H. .G....H. ..H.H... HG.G.H..",
                "PYORRPGY OBOPBGPO PRPOBPP. PYOBGORO Y.GYPR.R RGPYGB.Y GO.O.YGR .GROP.BB"),
            new GemMap("GB14", "Medieval Castle", "Hard", "T4 K6",
                "...K..K. ...K.... KT....T. ........ ........ ......T. .K...... ....TK..",
                "RPGBPGBB YYOGRPGG R.ROYG.G YBPYBYOY BOOBGBBR PGPPBY.G BPOGYRYR POBY.POG"),
            new GemMap("GB15", "Desert Oasis", "Hard", "W9 L6",
                "...W..W. ...WW.L. ........ ........ .L.....W LW...... ...LWW.. .L...WL.",
                "ORR.OB.O PYB..PBY YRORRGYB OYYPBBRP GYRRGBR. B.GPBGYY YOOG..PY OBYPY.YR"),
            new GemMap("GB16", "Enchanted Forest", "Hard", "T4 I8",
                "...I.... .I.I.... ........ ........ T......T T.....I. I......T I.I....I",
                "GGYPYOBB RPBPORGB RBOYYBBP OPBBOOYG .BPROGR. .PRRPGBP POYYPRY. GRROBGGR"),
            new GemMap("GB17", "Western Canyon", "Hard", "H7 G12 o15",
                ".G.H.G.H .......H GG....GG G......H ......G. .......H ....H..G ..GGGH..",
                "OPO.PRR. GYYRBGP. GBPRBYYP BBGOOGY. OGYBOBRR GPBRGOR. OBYP.GYP YYPGB.PO"),
            new GemMap("GB18", "Robot Laboratory", "Hard", "I8 W8 K4",
                ".K...... ..WI..I. ......KK IW.....I I.....I. ......W. I..IW..W W.W.W.K.",
                "RGGPGBPY BO.ROGOG BBRYBGPO P.RRYORG RBPOGRYO GRRYRR.R BOOB.GB. .G.P.OGP"),
            new GemMap("GB19", "Arabian Nights", "Expert", "I12 p20",
                ".I.I.... III..... ......I# #......I I....... ......I. .#.I..#I .I...#..",
                "RPRRGRGG BBGYRPOP PPBORRO. .GYGORGP GYOYYPPY ORPPOBBY R.RPPY.R BGYOB.RP"),
            new GemMap("GB20", "Halloween Manor", "Expert", "C6 G6",
                ".....C.. G......G ........ GC...... .C...... ........ .G.GG... .C.C.C..",
                "OPGRG.PB OYYRGROO BPYYOPPO R.RORBBP P.ORPBYO GPBYBYPR RPOYPOPO R.R.G.YO"),
            new GemMap("GB21", "Coral Atlantis", "Expert", "W8 K6",
                ".-K.-KK. ...W..W. -......W ........ .W.....K ......WK .-.--..W ..W...KW",
                "Y.GP.OPP OYY.RG.O .YGOPRP. GBOGGROY P.BBPYBR PYRBOO.G O.O..YB. BO.GYGY."),
            new GemMap("GB22", "Alpine Village", "Expert", "H8 L8",
                ".L...H.. .LH.#L.. .#...... #....... ......LH H......H .L..LHL. H..L..H#",
                "BOBYR.YY GG.O.POO B.GBGOGY .RPYRRBY GOGBRPG. .YGGPPY. BYYRP.RY .PGYOO.."),
            new GemMap("GB23", "Golden Pharaoh", "Expert", "T6 K8 G8",
                "..KT..G. ..T.G..G .K....T. ......T. KG.....K .......K ...GKG.G G.K.K.TT",
                "OYY.GRBP PB.YGYOO GRPOYR.R GPBPYP.G YPRPRRYR OGPOPBGY OYRGOPGP PROPOY.."),
            new GemMap("GB24", "Tropical Island", "Expert", "C6 I10",
                "I..I---. ..I..... ......II .C.....C .......C CI....IC ..C..I-I ..I.....",
                "YYGB...O GBYORRPR YGPGOYRP P.POYYB. BPYYPBR. .YRRYGB. GP.YPG.G YYPRBRRY"),
            new GemMap("GB25", "Mystic Monastery", "Legendary", "H8 T4 G8",
                "#GHH.G.H .G#..T#H H....... GH....#T .T...... .G...... H.G.T..G ...G..#H",
                ".R..BPY. RB.BP... .BYGOBBY Y.POBY.. R.RYYOGP PGGYRPRR .YOB.RRG OPGOYR.."),
            new GemMap("GB26", "Rainbow Sky", "Legendary", "C6 K8",
                ".--..KCK .CK..-.. ........ .-....K. ......-C .K....C. .C--...K K.-..K.C",
                "G..GPR.O Y.BOY.RP GGYPGYOG Y.GPROYG PYYGBB.. OGGRRG.G B...RROB RP.OYRP."),
            new GemMap("GB27", "Clockwork Factory", "Legendary", "H8 W6 L8",
                "WL....WH L..W.WWL WL...... .L...... L.....H. .H...... .L.HHH.. H.H..L..",
                ".PBYPY.. BRP.R..P .RPYOYYR GYRPBGOP OBBPPG.G R.BYGPOY OGG...OG .G.RORYG"),
            new GemMap("GB28", "Panda Kingdom", "Legendary", "T5 I9 G10",
                "G..G.I.. ...GG.G. I.....G. .T....I. .T....GG G.....I. GIIII... TT....IT",
                "GOBPBBRR BPRBBGBP POGYYPRG Y.GPOPRB P.RGRBOG BBOBBOGB GGBPGBYR ..BGYPO."),
            new GemMap("GB29", "Celestial Palace", "Legendary", "C6 H7 K6",
                "C#H..K.. ..C.K#.# .#....H. ......C. ......K. H.....CH H.CHKK#C ..K.H...",
                "...GPPOO OR.PB.Y. Y.RROG.G PBRPYP.P BPGPBRYR .BGBPB.. .G..YP.. POGG.BRB"),
            new GemMap("GB30", "Diamond Summit", "Legendary", "T4 H6 I8 L6 K6",
                "TI.TIL.K H...K.LI .L.....H TK....LH I......K .H....LT .KIH..K. .IH..ILI",
                ".YB.YYOP .PYPYOYR PGOGGRR. .OYGROP. PYGBOYOG O.BOGBY. PGO.OBBG PR.YBGYO"),
        };
    }
}

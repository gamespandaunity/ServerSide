namespace GamesPanda.MiniGames
{
    /// <summary>
    /// Tank Battle's 20 battlefields (owner's design v1.0, 25 Dec 2026; read out of it by script), 25 x 15 from the top left:
    /// . floor, # stands for good, X breaks, C grass or snow to drive over, E where enemies appear, 1 and 2 the players.
    /// </summary>
    public sealed class TankMap
    {
        public const int Wide = 25, High = 15;
        public readonly string id, name, cells;
        public readonly int[] enemies;      // scouts, standard, heavy, bosses
        TankMap(string id, string name, int scouts, int standard, int heavy, int bosses, string cells)
        {
            this.id = id; this.name = name; this.cells = cells;
            enemies = new[] { scouts, standard, heavy, bosses };
        }

        public static readonly TankMap[] All =
        {
            new TankMap("TB01", "Jungle Outpost", 4, 6, 2, 0,
                "....C#..#..#C#XX#X.#....." +
                ".1....E.X..X....X.E.C.XC." +
                "....X#.X#.X#.#X.#X.#.X#X." +
                "..X.CX..X...E...X.....X.." +
                "..#.X#XX#X.#.#..#XX#X.#X." +
                ".C...X.....X.XC.X....CX.." +
                "C.#CX#.X#X.#X#..#XX#XX#.." +
                ".E.....................E." +
                "..#XX#XX#..#X#.X#X.#XC#.C" +
                "..XC....X.CX.X.....X...C." +
                ".X#.X#XX#..#.#.X#XX#X.#.." +
                "..X.....X...E...X..XC.X.." +
                ".X#X.#.X#.X#.#X.#X.#X...." +
                ".CX.C.E.X....X..X.E....2." +
                ".....#.X#XX#C#..#..#C...."),
            new TankMap("TB02", "Sandstone Fortress", 4, 6, 2, 0,
                "....#X.#X.#X.X#XX#.X#XC#." +
                ".1..X.E...C...X...E..C.X." +
                "....##.#.X#..X#X.#.X#.X#." +
                "...CX..X.CX.E.X.....X...." +
                ".#..#.X#XX#X.X#..#..#..#." +
                ".X.CX...C.....X.....X..X." +
                "C..X#.X#.X#.CX#XX#XX#XC.." +
                ".E.....................E." +
                "..CX#XX#XX#XC.#X.#X.#X..C" +
                ".X..X.....X.....C...XC.X." +
                ".#..#..#..#X.X#XX#X.#..#." +
                "....X.....X.E.XC.X..XC..." +
                ".#X.#X.#.X#X..#X.#.##...." +
                ".X.C..E...X...C...E.X..2." +
                ".#CX#X.#XX#X.X#.X#.X#...."),
            new TankMap("TB03", "Frozen Frontier", 4, 6, 2, 0,
                "...X...#...CX..X#X...X..." +
                ".1.#X.E.X#..#.X#X.E.X#X.#" +
                "...X.C.CC......X........X" +
                "#..#X.#XC#..E.X#X.#XC#.X#" +
                "X..C..XX#X..............X" +
                "#XX#.X#X.#X.#..#X.#.X#XX#" +
                "X..C..X..X.C.........X..X" +
                ".E.#CX#X.#.....#.X#XC#.E." +
                "X..X.........C.X..X..C..X" +
                "#XX#X.#.X#..#.X#.X#X.#XX#" +
                "X..............X#XX..C..X" +
                "#X.#CX#.X#X.E..#CX#.X#..#" +
                "X........X......CC.C.X..." +
                "#.X#X.E.X#X.#..#X.E.X#.2." +
                "...X...X#X..XC...#...X..."),
            new TankMap("TB04", "Lava Foundry", 4, 6, 2, 0,
                "..........XX...X........." +
                ".1....E.#X##X#.##.E..X#X." +
                "....X#.#..#X.X.XX..XC.XC." +
                ".X#.X#XX#.#.E..X#..#XX#X." +
                ".........CXX.C.X#X.C..X.." +
                ".X#XX#XX#..#X#CX#XX#.X#.." +
                "..#.CX.C...XC...X..X....." +
                ".E..X#.C#..#.#..#C.#X..E." +
                ".....X..X...CX...C.XC.#.." +
                "..#X.#XX#XC#X#..#XX#XX#X." +
                "..X..C.X#X.C.XXC........." +
                ".X#XX#..#X..E.#.#XX#X.#X." +
                ".CX.CX..XX.X.X#..#.#X...." +
                ".X#X..E.##.#X##X#.E....2." +
                ".........X...XX.........."),
            new TankMap("TB05", "Neon Metropolis", 4, 6, 2, 2,
                "...#X...X.XX.......#...C." +
                ".1.X#.E.#.##XX#X..E.#CX#X" +
                "....X...X.XX.....X..X..X." +
                "C#.X#X.#..#.E.##.#..#.X#." +
                ".....C....XC.CCX....X..XC" +
                ".#XX#XX#.X#.CX#XX#X.#.X#." +
                "........#XX....C.X...C..." +
                ".E.X#XX#X.#X.X#.X#XX#X.E." +
                "...C...X.C....XX#........" +
                ".#X.#.X#XX#XC.#X.#XX#XX#." +
                "CX..X....XCC.CX....C....." +
                ".#X.#..#.##.E.#..#.X#X.#C" +
                ".X..X..X.....XX.X...X...." +
                "X#XC#.E..X#XX##.#.E.#X.2." +
                ".C...#.......XX.X...X#..."),
            new TankMap("TB06", "Harbour Siege", 4, 8, 2, 0,
                "...#C....#XX#.X#X...X#..#" +
                ".1.X..E.#C....CXC.E.....X" +
                "...#X....#....X#X...X#X.#" +
                "..C.C.X.....E..X.....X.CX" +
                "#X.#XC#XX#....X#XX#X.#..#" +
                "X..X..C..X..X.C..XX..X..X" +
                "#.X#.X##.#.X#X.#X##X.#X.#" +
                ".E....XX.XC...CX.XX....E." +
                "#.X#.X##X#.X#X.#.##X.#X.#" +
                "X..X..XX..C.X..X..C..X..X" +
                "#..#.X#XX#X....#XX#CX#.X#" +
                "XC.X.....X..E.....X.C.C.." +
                "#.X#X...X#X....#....X#..." +
                "X.....E.CXC....C#.E..X.2." +
                "#..#X...X#X.#XX#....C#..."),
            new TankMap("TB07", "Midnight Citadel", 4, 8, 2, 0,
                ".....#.X#.X#X#.X#X.#XX#X." +
                ".1....E.CCCX.X....E...X.C" +
                "....X#..#XX#.#XX#X.#.X#X." +
                "..C..X..X...E...X..X..X.C" +
                "..#.X#X.#XX#.#..#XX#.X#X." +
                ".X#X.X..XC..............." +
                "..#..#X.#XX#.#XX#X.#XC#.." +
                ".E...XC...CC.CC...CX...E." +
                "..#CX#.X#XX#.#XX#.X#..#.." +
                "...............CX..X.X#X." +
                ".X#X.#XX#..#.#XX#.X#X.#.." +
                "C.X..X..X...E...X..X..C.." +
                ".X#X.#.X#XX#.#XX#..#X...." +
                "C.X...E....X.XCCC.E....2." +
                ".X#XX#.X#X.#X#X.#X.#....."),
            new TankMap("TB08", "Orbital Station", 4, 10, 2, 0,
                "....#X.#C.#...#X##.X#..#X" +
                ".1....E...X..CX...E.X..X." +
                "....#..#X.#X.X#CX#..#..#C" +
                ".C..X.CX..X.E....X..#X..." +
                ".#X##XX#.X#X.X#.X#X.#..#X" +
                ".XCXX.C...XX..X..X..X..XC" +
                "C.CX#.X#CX##..#XX#.X#X..." +
                ".E..X.....XX.XX.....X..E." +
                "...X#X.#XX#..##XC#X.#XC.C" +
                "CX..X..X..X..XX...C.XXCX." +
                "X#..#.X#X.#X.X#X.#XX##X#." +
                "...X#..X....E.X..XC.X..C." +
                "C#..#..#XC#X.X#.X#..#...." +
                ".X..X.E...XC..X...E....2." +
                "X#..#X.##X#...#.C#.X#...."),
            new TankMap("TB09", "Industrial Complex", 4, 10, 2, 0,
                "...X#X...X..C..X.....X..X" +
                ".1.#X.E.X#CX#XX#..E..#X.#" +
                ".......C.X.......C.#.X#.X" +
                "#X.#XX#.X#..E.X#X.#..#X.#" +
                "X....XXC........CX#..X..X" +
                "#.X#X##X.#XX#.C#..#CX#C.#" +
                "..CX.X.......X#X..X.CXC.X" +
                ".E.#.X#XX#X...X#XX#X.#.E." +
                "X.CXC.X..X#X.......X.XC.." +
                "#.C#XC#..#C.#XX#.X##X#X.#" +
                "X..X..#XC........CXX....X" +
                "#.X#..#.X#X.E..#X.#XX#.X#" +
                "X.#X.#.C.......X.C......." +
                "#.X#..E..#XX#XC#X.E.X#.2." +
                "X..X.....X..C..X...X#X..."),
            new TankMap("TB10", "Royal India", 4, 8, 2, 2,
                "....C....X#..X.XX.....X.." +
                ".1..C.E.#XX#.#.##.E.CX#.C" +
                ".....#...C.X.X.X.C.X.X#X." +
                "#X#XX#..#.C.E..C#XX#.X#.." +
                "#XX....CX#XX....X#XX..X.." +
                "XX#XX#XX#XX###.X##X#X.#X." +
                "..C#..C......X..........." +
                ".E.XX#XX#C.#.#.C#XX#XX.E." +
                "...........X......C..#C.." +
                ".X#.X#X##X.###XX#XX#XX#XX" +
                "..X..XX#X....XX#XC....XX#" +
                "..#X.#XX#C..E.C.#..#XX#X#" +
                ".X#X.X.C.X.X.X.C...#....." +
                "C.#XC.E.##.#.#XX#.E.C..2." +
                "..X.....XX.X..#X....C...."),
            new TankMap("TB11", "Canyon Crossing", 4, 10, 4, 0,
                "....C...X.....C....CX...C" +
                ".1..#.E.#X#X.X#XC.E.#X.#." +
                "....X..X.#X..X#....C...X." +
                ".#XX#XX#.X#.E.#CX#X.#.X#X" +
                ".XX.X#....C..X#..X#XX..C." +
                ".##C#X.#X.#X.X#X.#X##X.#X" +
                "..X....X#XX...X..XC.XC..." +
                ".E.X#CX#.X#X.X#X.#XC#X.E." +
                "...CX.CX..X...XX#X....X.." +
                "X#.X##X#.X#X.X#.X#.X#C##." +
                ".C..XX#X..#X..C....#X.XX." +
                "X#X.#.X#XC#.E.#X.#XX#XX#." +
                ".X...C....#X..X#.X..X...." +
                ".#.X#.E.CX#X.X#X#.E.#..2." +
                "C...XC....C.....X...C...."),
            new TankMap("TB12", "Coral Reef Base", 4, 10, 4, 0,
                "...#XC...#X.#.C#....X#..#" +
                ".1.X..E.C.C.X..X..E....X#" +
                "...#...X.#X....#X...X#XX#" +
                ".C..C.X#.X..E..X#XX..X..X" +
                "#XX#X.#XX#...CX#XX#X.#.C#" +
                "....C.C.XX..X....X#X....X" +
                "#.C#XX#X##XX#.C#XX#X.#X.#" +
                ".E.X.CX#XX.....XX#XC.X.E." +
                "#.X#.X#XX#C.#XX##X#XX#C.#" +
                "X....X#X....X..XX.C.C...." +
                "#C.#.X#XX#XC...#XX#.X#XX#" +
                "X..X..XX#X..E..X.#X.C..C." +
                "#XX#X...X#....X#.X...#..." +
                "#X....E..X..X.C.C.E..X.2." +
                "#..#X....#C.#.X#...CX#..."),
            new TankMap("TB13", "Bamboo Valley", 4, 10, 4, 0,
                "...C.#.X#XX#X#XX#C.#XX##X" +
                ".1....E.#C........E.C.XX." +
                "....X#..#XX#.#.X#X.#.X#.." +
                "..X..XC.#X..E.CCX..X#XX.C" +
                ".X#XX#XX#X.#.#XX#..#XX#.." +
                ".C...X.CX.CX....X..X..X.." +
                "C.#XX#..#XX#X#.X#..#X.#.." +
                ".E.....CX.......XC.....E." +
                "..#.X#..#X.#X#XX#..#XX#.C" +
                "..X..X..X....XC.XC.X...C." +
                "..#XX#..#XX#.#.X#XX#XX#X." +
                "C.XX#X..XCC.E..X#.CX..X.." +
                "..#X.#.X#X.#.#XX#..#X...." +
                ".XX.C.E........C#.E....2." +
                "X##XX#.C#XX#X#XX#X.#.C..."),
            new TankMap("TB14", "Medieval Stronghold", 4, 12, 4, 0,
                "....#..#.X#X.X#.X#.X#XX#." +
                ".1.CX.E...X.CCX...E.X..C." +
                "...X#X.#X.#X.X#X.#.X#.X#X" +
                ".X.X#...C.X.E....X......." +
                "X#.C#X.#XC#X.X#XX#.##XX#X" +
                ".X..C..X...C.CX.....C##.X" +
                "...C#X.#C.#X.X#X.#X##XX.#" +
                ".E...XCX#XX...XX#XCX...E." +
                "#.XX##X#.X#X.X#.C#.X#C..." +
                "X.##C.....XC.C...X..C..X." +
                "X#XX##.#XX#X.X#CX#.X#C.#X" +
                ".......X....E.X.C...#X.X." +
                "X#X.#X.#.X#X.X#.X#.X#X..." +
                ".C..X.E...XCC.X...E.XC.2." +
                ".#XX#X.#X.#X.X#X.#..#...."),
            new TankMap("TB15", "Crystal Mines", 4, 10, 4, 2,
                ".........X....CC........X" +
                ".1.#X.E.X#.X#XX#X.E.##XX#" +
                "...XXC.#XX....CX...C#XC.X" +
                "#CX##.#C.#X.E..#XX#.X#X.#" +
                "X..X..C...C...CX.....#X.X" +
                "#X.#.X#XX#.X#XX#.X#XX##.#" +
                "X..X.X#X.XC.XC.X..X##X..X" +
                ".E.#..#X.#XC.CX#.X#..#.E." +
                "X..X##X..X.CX.CX.X#X.X..X" +
                "#.##XX#X.#XX#X.#XX#X.#.X#" +
                "X.X#.....XC...C...C..X..X" +
                "#.X#X.#XX#..E.X#.C#.##XC#" +
                "X.CX#C...XC....XX#.CXX..." +
                "#XX##.E.X#XX#X.#X.E.X#.2." +
                "X........CC....X........."),
            new TankMap("TB16", "Autumn Village", 4, 12, 4, 0,
                ".......CX..C...CXC..C.X.." +
                ".1.X..E.#X.#X#X.#.E.XX#X." +
                "...#XX..C....X.....###X.." +
                "CX#X##X.#X..E..##CX#X##C." +
                "..C.XXX##XXX..XX...X.XX.C" +
                ".X#XX#XX#X##.##X#CX#.##X." +
                "..X.......X#.XX#X..XCX..C" +
                ".E...#XX#XX#.#XX#XX#...E." +
                "C..XCX..X#XX.#X.......X.." +
                ".X##.#XC#X##.##X#XX#XX#X." +
                "C.XX.X...XX..XXX##XXX.C.." +
                ".C##X#XC##..E..X#.X##X#XC" +
                "..X###.....X....C..XX#..." +
                ".X#XX.E.#.X#X#.X#.E..X.2." +
                "..X.C..CXC...C..XC......."),
            new TankMap("TB17", "Arctic Research Base", 4, 14, 4, 0,
                "...#X....CX..C.C#X..C...." +
                ".1.X#.E..X#XCX#.#.E.#CX#C" +
                ".......X.....CX.#X..X.CX." +
                "##.X#.##XX#.E.#.X#.X#XC#X" +
                "XX..X..##XX..CXX#X..X.CX#" +
                "X#X.##.#X.#X.X#XX#.X#XX#X" +
                "C...XX.X.CX#.....X......." +
                ".E.X#XX#CX#X.X#XC#XX#X.E." +
                ".......X.....#XC.X.XX...C" +
                "X#XX#X.#XX#X.X#.X#.##.X#X" +
                "#XC.X..X#XXC..XX##..X..XX" +
                "X#CX#X.#X.#.E.#XX##.#X.##" +
                ".XC.X..X#.XC.....X......." +
                "C#XC#.E.#.#XCX#X..E.#X.2." +
                "....C..X#C.C..XC....X#..."),
            new TankMap("TB18", "Sakura District", 4, 14, 4, 0,
                "...#X...X#XX#XX#X...X##X#" +
                ".1.X..E....CX.....E..X..X" +
                "...#XX.X.#X....#X...X##.#" +
                "#XCXX#X#X#X.E.C...X..XX.X" +
                "#C.#XX#..#X...X#XX#.X#..#" +
                "#X....C.CCCC.CX#CCX..XC.X" +
                "#..#XX#X.#XX#..#CX#XX#X.#" +
                ".E....X.CX#...#XC.X....E." +
                "#.X#XX#XC#..#XX#.X#XX#..#" +
                "X.CX..XCC#XC.CCCC.C....X#" +
                "#..#X.#XX#X...X#..#XX#.C#" +
                "X.XX..X...C.E.X#X#X#XXCX#" +
                "#.##X...X#....X#.X.XX#..." +
                "X..X..E.....XC....E..X.2." +
                "#X##X...X#XX#XX#X...X#..."),
            new TankMap("TB19", "Oasis City", 4, 14, 4, 0,
                "....X#..#.X#X#XX#..#XX#X." +
                ".1.X..E...CXCX..C.E...X.." +
                "...#.#.X##.#.#X.#X.#X.#XC" +
                "C.XX.X..X...E..XX#XX.CX.." +
                ".X#XX#X.#CX#.#X##X##CX#X." +
                "..X.C.C.XX#X...XC.XX..X.." +
                "..#X.#X.#XX#X#CX#.X#CX#.." +
                ".E.C.XC.X#.....#X.CX.C.E." +
                "..#XC#X.#XC#X#XX#.X#.X#.." +
                "..X..XX.CX...X#XX.C.C.X.." +
                ".X#XC##X##X#.#XC#.X#XX#X." +
                "..XC.XX#XX..E...X..X.XX.C" +
                "CX#.X#.X#.X#.#.##X.#.#..." +
                "..X...E.C..XCXC...E..X.2." +
                ".X#XX#..#XX#X#X.#..#X...."),
            new TankMap("TB20", "Panda Fortress", 4, 12, 6, 2,
                "...X#C.#XX#X..#X.#.X#XX#X" +
                ".1....E...XXC.X#..E.X..XC" +
                "...X#..#.X##.X#XX#.X#.X#." +
                ".X#XXX##.C..E.XC.X....CXC" +
                ".#.X#XX#.##X.X#.X#XX#CX#." +
                ".X.XX..C..X..CX.CC.CC.XX." +
                "...##..#XX#XCX#XX#X.#X#.." +
                ".E.#X....CX#.#XC....X#.E." +
                "..#X#.X#XX#XCX#XX#..##..." +
                ".XX.CC.CC.XC..X..C..XX.X." +
                ".#XC#XX#X.#X.X##.#XX#X.#." +
                "CXC....X.CX.E..C.##XXX#X." +
                ".#X.#X.#XX#X.##X.#..#X..." +
                "CX..X.E..#X.CXX...E....2." +
                "X#XX#X.#.X#..X#XX#.C#X..."),
        };
    }
}

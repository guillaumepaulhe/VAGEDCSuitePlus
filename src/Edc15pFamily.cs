using System;
using System.Collections.Generic;
using System.Text;

namespace VAGSuite
{
    /// <summary>
    /// The EDC15P program families the patches support (rea-edc15p deliverables/inventaire_familles_edc15p.md).
    /// The patches are written for the 038906019EP program (SW 1037362631): their RAM addresses and code offsets are EP ones.
    /// A Platform translates them for another program: R() for a RAM / DPP0 address, C() for a file offset of code.
    /// <list type="bullet">
    /// <item>EP family (F1, 45 versions): program code equal to the EP apart from the ident strings, the checksums and the block
    /// 0x16B50-0x17FF9 (shifted by 0x10, no patch point): identity.</item>
    /// <item>LA family (F2, 36 versions: 038906019LA KG KJ LC LJ LM MS NA..NT PA PB, 045906019B*, CA): program code equal in
    /// the 36 versions apart from the ident strings and the checksums. Every address below was found by aligning the EP and
    /// the LA 1037368941 programs (rea-edc15p tools/xmap2.py: 87.6 % of the instructions aligned) and checked by disassembling
    /// both sides at each patch point (notes Phase 6).</item>
    /// <item>KE family (F8, 7 versions: 038906019KE KH KB KP BH, LA SW 1037366587) and HQ family (F6, 7 versions 1.9 TDI:
    /// 038906019HQ HR HT AG FS JM): one program code per family, ported the same way (notes Phase 7).</item>
    /// <item>Fast diag only, 1.9 TDI versions only (the 045906019 1.2 / 1.4 TDI sharing a program are not listed):
    /// EA (F3), DS (F5), FC (F7), AF (F13), CJ (F4, with 038906019AJ SW 1037354614) and AR SW 1037352270 (F9). F4 and F9
    /// put their codeblocks at 0x58000 / 0x64000 / 0x70000 and have no filler after 0x40000: their routines go in the filler
    /// at the end of page 0x24 (0x13400-0x13FC0).</item>
    /// </list>
    /// A platform is recognised by its SW number and the MD5 of its KW1281 driver (hooks excluded).
    /// The number of codeblocks varies (1, 2 or 3; an unused codeblock is 0xC3 filler).
    /// </summary>
    public static class Edc15pFamily
    {
        public const int SwOffset = 0x10046;

        public class Platform
        {
            public string Name;
            /// <summary>SW number, part number.</summary>
            public string[,] Versions;
            public int[][] DriverRanges;
            public string DriverFingerprint;
            /// <summary>Raw boost (g11.3 variable) to mbar, from the KW1281 scaling of the measuring group.</summary>
            public double BoostMbarPerBit;
            /// <summary>Codeblock window offset of the SVBL boost limiter word.</summary>
            public int SvblOffset;
            /// <summary>File offsets of the fast diag group routine and of the stream routine, in a 0xC3 filler run that ends at FreeEnd (exclusive).</summary>
            public int GroupCode, StreamCode = 0x4BF00, FreeEnd = 0x4BFFA;
            /// <summary>Codeblock DPP0 windows (file) where this program can have a codeblock.</summary>
            public int[] Windows = Edc15pFamily.Windows;
            /// <summary>The checksum type that verifies every original of the family (Tools.UpdateChecksum), Unknown = chosen
            /// from the file: V4.1 2002 for LA / KE / HQ (V4.1 does not verify them), V4.1v2 for CJ / AR (V4.1 header at 0x58008).</summary>
            public ChecksumType Checksum = ChecksumType.Unknown;
            readonly Dictionary<int, int> ram = new Dictionary<int, int>(), code = new Dictionary<int, int>();
            public bool Identity;

            public void Ram(params int[] pairs) { for (int i = 0; i < pairs.Length; i += 2) ram[pairs[i]] = pairs[i + 1]; }
            public void Code(params int[] pairs) { for (int i = 0; i < pairs.Length; i += 2) code[pairs[i]] = pairs[i + 1]; }

            /// <summary>This program's RAM (or DPP0 codeblock) address for the EP one; ArgumentException when not mapped.</summary>
            public int R(int ep)
            {
                if (Identity) return ep;
                int v;
                if (ram.TryGetValue(ep, out v)) return v;
                throw new ArgumentException("0x" + ep.ToString("X4") + " (038906019EP address) has no known equivalent in the " + Name + " program");
            }

            /// <summary>Whether R(ep) is known.</summary>
            public bool HasRam(int ep) { return Identity || ram.ContainsKey(ep); }

            /// <summary>This program's file offset for the EP code offset; ArgumentException when not mapped.</summary>
            public int C(int ep)
            {
                if (Identity) return ep;
                int v;
                if (code.TryGetValue(ep, out v)) return v;
                throw new ArgumentException("code 0x" + ep.ToString("X5") + " (038906019EP) has no known equivalent in the " + Name + " program");
            }

            readonly Dictionary<int, int> bits = new Dictionary<int, int>();

            /// <summary>EP bit (word, bit number) -> this program's bit, when the bit number changes too.</summary>
            public void Bit(int epWord, int epBit, int word, int bit) { bits[epWord << 4 | epBit] = word << 4 | bit; }

            /// <summary>BSET (opLow 0x0F) / BCLR (opLow 0x0E) of the EP bit epWord.epBit: { bit &lt;&lt; 4 | opLow, bitoff }.</summary>
            public byte[] BitOp(int opLow, int epWord, int epBit)
            {
                int wb;
                if (!bits.TryGetValue(epWord << 4 | epBit, out wb)) wb = R(epWord) << 4 | epBit;
                return new byte[] { (byte)((wb & 0xF) << 4 | opLow), (byte)(((wb >> 4) - 0xFD00) / 2) };
            }
        }

        public static readonly Platform EP, LA, KE, HQ, EA, DS, FC, AF, CJ, AR;
        public static readonly Platform[] Platforms;

        static Edc15pFamily()
        {
            EP = new Platform();
            EP.Name = "038906019EP";
            EP.Identity = true;
            EP.Versions = new string[,] {
                { "1037351908", "038906019GG" }, { "1037362173", "038906019ER" }, { "1037362174", "038906019FN" }, { "1037362175", "038906019CF" },
                { "1037362470", "038906019FE" }, { "1037362471", "038906019FG" }, { "1037362484", "038906019FK" }, { "1037362614", "038906019FP" },
                { "1037362631", "038906019EP" }, { "1037362632", "038906019EQ" }, { "1037362633", "038906019EN" }, { "1037362684", "038906019FE" },
                { "1037362701", "038906019EN" }, { "1037362702", "038906019GQ" }, { "1037362704", "038906019ER" }, { "1037362705", "038906019FP" },
                { "1037362706", "038906019FE" }, { "1037362707", "038906019FK" }, { "1037362796", "038906019FG" }, { "1037362845", "038906019CK" },
                { "1037362894", "038906019GL" }, { "1037363142", "038906019HJ" }, { "1037363166", "038906019AT" }, { "1037363170", "038906019HK" },
                { "1037363171", "038906019HH" }, { "1037363212", "038906019GS" }, { "1037363213", "038906019GQ" }, { "1037363228", "038906019FT" },
                { "1037363230", "038906019JL" }, { "1037363556", "038906019DQ" }, { "1037363696", "038906019DL" }, { "1037363698", "038906019DE" },
                { "1037363709", "038906019DD" }, { "1037363740", "038906019FP" }, { "1037363955", "038906019MQ" }, { "1037366047", "038906019JQ" },
                { "1037366049", "038906019JP" }, { "1037366202", "038906019FH" }, { "1037366203", "038906019AT" }, { "1037366272", "038906019HJ" },
                { "1037366273", "038906019FT" }, { "1037366661", "038906019HH" }, { "1037366929", "038906019GQ" }, { "1037366946", "038906019GS" },
                { "1037367003", "038906019LP" } };
            EP.DriverRanges = new int[][] { new[] { 0x29680, 0x296A2 }, new[] { 0x296A6, 0x29700 }, new[] { 0x312C0, 0x3141E }, new[] { 0x31422, 0x314A0 } };
            EP.DriverFingerprint = "d63cc2778622fffc108cddd457084f84";
            EP.BoostMbarPerBit = 1.00269;           // g11.3: type 0x08, a = 117, k = 857
            EP.SvblOffset = 0x1C84;
            EP.GroupCode = 0x49D40;

            LA = new Platform();
            LA.Name = "038906019LA";
            LA.Versions = new string[,] {
                { "1037367361", "045906019BA" }, { "1037368175", "045906019BF" }, { "1037368177", "045906019BG" }, { "1037368178", "045906019BM" },
                { "1037368183", "038906019LC" }, { "1037368194", "045906019BH" }, { "1037368406", "038906019LA" }, { "1037368577", "038906019KJ" },
                { "1037368578", "038906019KG" }, { "1037368726", "038906019KJ" }, { "1037368941", "038906019LA" }, { "1037369570", "038906019LM" },
                { "1037369953", "038906019LJ" }, { "1037369971", "038906019NF" }, { "1037370445", "038906019LJ" }, { "1037370651", "038906019MS" },
                { "1037371258", "038906019NE" }, { "1037371260", "038906019ND" }, { "1037371263", "038906019NA" }, { "1037371274", "038906019NC" },
                { "1037371530", "038906019NJ" }, { "1037372304", "038906019NF" }, { "1037375021", "045906019BN" }, { "1037375541", "045906019CA" },
                { "1037375965", "038906019NL" }, { "1037375968", "045906019BT" }, { "1037376317", "045906019BP" }, { "1037377186", "038906019NL" },
                { "1037377261", "045906019BR" }, { "1037377262", "045906019BQ" }, { "1037378317", "038906019PB" }, { "1037378813", "038906019NT" },
                { "1037378832", "045906019BP" }, { "1037378836", "045906019CA" }, { "1037378959", "038906019PA" }, { "1037386363", "038906019NS" } };
            LA.DriverRanges = new int[][] { new[] { 0x2A7F0, 0x2A812 }, new[] { 0x2A816, 0x2A870 }, new[] { 0x31AC4, 0x31C22 }, new[] { 0x31C26, 0x31CA4 } };
            LA.DriverFingerprint = "b53a57a828750e6baae4dbe11a5db01f";
            LA.BoostMbarPerBit = 0.9996;            // g11.3: type 0x08, a = 120, k = 833
            LA.SvblOffset = 0x1D48;                 // suite SVBL sequence one (D2 00 FC 03 ...) + 16
            LA.GroupCode = 0x4AA00;                 // 0xC3 run 0x4A904-0x4BFFA (0x49D40 is code in LA)
            LA.Checksum = ChecksumType.VAG_EDC15P_V41_2002;
            LA.Ram(
                // measuring values (group table of codeblock 1: same slot, type and id)
                0xF94A, 0xF94A, 0xF944, 0xF944, 0xC5E6, 0xC602, 0xC19E, 0xC1AE, 0xC1B8, 0xC1C8, 0xC5BE, 0xC5DA, 0xD92C, 0xD92A,
                0xC270, 0xC27E, 0xC1AE, 0xC1BE, 0xC19C, 0xC1AC, 0xC034, 0xC038, 0xC032, 0xC036, 0xC57E, 0xC59A,
                // injection: quantity (C4BE, its copy C5A4), start of injection before / after the clamp
                0xC4BE, 0xC4DA, 0xC5A4, 0xC5C0, 0xC4B8, 0xC4D4, 0xF93E, 0xF93E,
                // N75 override, clutch, brake, CAN rpm byte
                0xC536, 0xC552, 0xC361, 0xC375, 0xC364, 0xC378, 0xCB1A, 0xCAFC,
                // patch RAM: no direct reference in either program (gaps D52C-D6CE EP, D53C-D6DE LA, D538-D6DA KE, D52C-D6CE HQ)
                0xD650, 0xD650, 0xD651, 0xD651, 0xD654, 0xD654, 0xD656, 0xD656, 0xD658, 0xD658, 0xD65A, 0xD65A,
                0xD65C, 0xD65C, 0xD660, 0xD660, 0xD662, 0xD662, 0xD664, 0xD664, 0xD666, 0xD666, 0xD668, 0xD668, 0xD66A, 0xD66A, 0xD66C, 0xD66C, 0xD66E, 0xD66E, 0xD670, 0xD670, 0xD672, 0xD672,
                // KW1281 driver and application (driver RAM +0x0A)
                0xCF5E, 0xCF9A, 0xCF62, 0xCF9E, 0xE3FA, 0xE404, 0xE3FE, 0xE408, 0xE3FF, 0xE409, 0xE402, 0xE40C, 0xE4AC, 0xE4B6,
                0xE558, 0xE562, 0xE562, 0xE56C, 0xE564, 0xE56E, 0xE568, 0xE572, 0xE569, 0xE573, 0xE56B, 0xE575, 0xE57E, 0xE588,
                0xE57F, 0xE589, 0xF956, 0xF956, 0xF978, 0xF978, 0xF97D, 0xF97D, 0xC296, 0xC2A6, 0xC4F0, 0xC50C, 0xFD50, 0xFD54,
                // codeblock (DPP0): KW1281 timing table pointer, codeblock id byte
                0x13EA, 0x140A, 0x1C4C, 0x1CE6);
            LA.Code(
                0x14764, 0x14784, 0x47030, 0x4715C, 0x46ECA, 0x46FF6,                     // multimap, start of injection, NLS hooks
                0x296A2, 0x2A812, 0x296A6, 0x2A816, 0x296F4, 0x2A864,                     // KW1281 group handler: hook, back, epilogue
                0x3141E, 0x31C22, 0x31422, 0x31C26, 0x3140A, 0x31C0E, 0x3149C, 0x31CA0,   // TX state 5, end of block, common exit
                0x3009E, 0x308A2, 0x301B6, 0x309BA, 0x30ED2, 0x316D6, 0x314E4, 0x31CE8,   // MOV S0BG,#0x33
                0x1A000, 0x1A000, 0x1A200, 0x1A200, 0x1A280, 0x1A280);                    // routine areas (0xC3 in both)

            // F8 (7 versions, 23 files): program close to the LA one (same LA boost scaling and RAM layout up to 0xC600),
            // KW1281 driver at the EP offsets with its RAM shifted by +6 and the TX busy bit FD50.3 -> FD52.11.
            KE = new Platform();
            KE.Name = "038906019KE";
            KE.Versions = new string[,] {
                { "1037366292", "038906019KH" }, { "1037366297", "038906019KE" }, { "1037366299", "038906019KB" }, { "1037366587", "038906019LA" },
                { "1037366689", "038906019BH" }, { "1037366912", "038906019KP" }, { "1037369546", "038906019BH" } };
            KE.DriverRanges = new int[][] { new[] { 0x2A11C, 0x2A13E }, new[] { 0x2A142, 0x2A19C }, new[] { 0x312C0, 0x3141E }, new[] { 0x31422, 0x314A0 } };
            KE.DriverFingerprint = "e34f88b065112758d06fa4e931fb4287";
            KE.BoostMbarPerBit = 0.9996;            // g11.3: type 0x08, a = 120, k = 833
            KE.SvblOffset = 0x1D1A;
            KE.GroupCode = 0x4AA00;                 // 0xC3 run 0x49E24-0x4BFFA
            KE.Checksum = ChecksumType.VAG_EDC15P_V41_2002;
            KE.Ram(
                0xF94A, 0xF94A, 0xF944, 0xF944, 0xC5E6, 0xC5FA, 0xC19E, 0xC1A8, 0xC1B8, 0xC1C2, 0xC5BE, 0xC5D2, 0xD92C, 0xD92A,
                0xC270, 0xC278, 0xC1AE, 0xC1B8, 0xC19C, 0xC1A6, 0xC034, 0xC038, 0xC032, 0xC036, 0xC57E, 0xC592,
                0xC4BE, 0xC4D2, 0xC5A4, 0xC5B8, 0xC4B8, 0xC4CC, 0xF93E, 0xF93E,
                0xC536, 0xC54A, 0xC361, 0xC36E, 0xC364, 0xC371, 0xCB1A, 0xCAFA,
                0xD650, 0xD650, 0xD651, 0xD651, 0xD654, 0xD654, 0xD656, 0xD656, 0xD658, 0xD658, 0xD65A, 0xD65A,
                0xD65C, 0xD65C, 0xD660, 0xD660, 0xD662, 0xD662, 0xD664, 0xD664, 0xD666, 0xD666, 0xD668, 0xD668, 0xD66A, 0xD66A, 0xD66C, 0xD66C, 0xD66E, 0xD66E, 0xD670, 0xD670, 0xD672, 0xD672,
                0xCF5E, 0xCF84, 0xCF62, 0xCF88, 0xE3FA, 0xE400, 0xE3FE, 0xE404, 0xE3FF, 0xE405, 0xE402, 0xE408, 0xE4AC, 0xE4B2,
                0xE558, 0xE55E, 0xE562, 0xE568, 0xE564, 0xE56A, 0xE568, 0xE56E, 0xE569, 0xE56F, 0xE56B, 0xE571, 0xE57E, 0xE584,
                0xE57F, 0xE585, 0xF956, 0xF956, 0xF978, 0xF978, 0xF97D, 0xF97D, 0xC296, 0xC2A0, 0xC4F0, 0xC504,
                0x13EA, 0x13FC, 0x1C4C, 0x1CB8);
            KE.Bit(0xFD50, 3, 0xFD52, 11);
            KE.Code(
                0x14764, 0x14784, 0x47030, 0x46A4C, 0x46ECA, 0x468E6,
                0x296A2, 0x2A13E, 0x296A6, 0x2A142, 0x296F4, 0x2A190,
                0x3141E, 0x3141E, 0x31422, 0x31422, 0x3140A, 0x3140A, 0x3149C, 0x3149C,
                0x3009E, 0x3009E, 0x301B6, 0x301B6, 0x30ED2, 0x30ED2, 0x314E4, 0x314E4,
                0x1A000, 0x1A000, 0x1A200, 0x1A200, 0x1A280, 0x1A280);

            // F6 (7 versions 1.9 TDI, 22 files; the 045906019 AL / AP / AQ 1.4 TDI share the program but are not listed): program
            // close to the EP one (97.2 % aligned), KW1281 driver RAM +2, boost shown with formula 0x12 (0.04 x 255 x 980 / 10000).
            HQ = new Platform();
            HQ.Name = "038906019HQ";
            HQ.Versions = new string[,] {
                { "1037351915", "038906019HQ" }, { "1037351990", "038906019AG" }, { "1037362602", "038906019FS" }, { "1037363220", "038906019JM" },
                { "1037363252", "038906019HQ" }, { "1037363697", "038906019HT" }, { "1037366017", "038906019HR" } };
            HQ.DriverRanges = new int[][] { new[] { 0x296BE, 0x296E0 }, new[] { 0x296E4, 0x2973E }, new[] { 0x312C0, 0x3141E }, new[] { 0x31422, 0x314A0 } };
            HQ.DriverFingerprint = "181c163df47d80424f7fe9ee5c0b549f";
            HQ.BoostMbarPerBit = 0.9996;            // g11.3: type 0x12, a = 255, k = 980
            HQ.SvblOffset = 0x1CB2;
            HQ.GroupCode = 0x4AA00;                 // 0xC3 run 0x4A904-0x4BFFA
            HQ.Checksum = ChecksumType.VAG_EDC15P_V41_2002;
            HQ.Ram(
                0xF94A, 0xF94A, 0xF944, 0xF944, 0xC5E6, 0xC5EE, 0xC19E, 0xC1A0, 0xC1B8, 0xC1BA, 0xC5BE, 0xC5C6, 0xD92C, 0xD92C,
                0xC270, 0xC270, 0xC1AE, 0xC1B0, 0xC19C, 0xC19E, 0xC034, 0xC034, 0xC032, 0xC032, 0xC57E, 0xC586,
                0xC4BE, 0xC4C6, 0xC5A4, 0xC5AC, 0xC4B8, 0xC4C0, 0xF93E, 0xF93E,
                0xC536, 0xC53E, 0xC361, 0xC364, 0xC364, 0xC367, 0xCB1A, 0xCAFA,
                0xD650, 0xD650, 0xD651, 0xD651, 0xD654, 0xD654, 0xD656, 0xD656, 0xD658, 0xD658, 0xD65A, 0xD65A,
                0xD65C, 0xD65C, 0xD660, 0xD660, 0xD662, 0xD662, 0xD664, 0xD664, 0xD666, 0xD666, 0xD668, 0xD668, 0xD66A, 0xD66A, 0xD66C, 0xD66C, 0xD66E, 0xD66E, 0xD670, 0xD670, 0xD672, 0xD672,
                0xCF5E, 0xCF4A, 0xCF62, 0xCF4E, 0xE3FA, 0xE3FC, 0xE3FE, 0xE400, 0xE3FF, 0xE401, 0xE402, 0xE404, 0xE4AC, 0xE4AE,
                0xE558, 0xE55A, 0xE562, 0xE564, 0xE564, 0xE566, 0xE568, 0xE56A, 0xE569, 0xE56B, 0xE56B, 0xE56D, 0xE57E, 0xE580,
                0xE57F, 0xE581, 0xF956, 0xF956, 0xF978, 0xF978, 0xF97D, 0xF97D, 0xC296, 0xC298, 0xC4F0, 0xC4F8, 0xFD50, 0xFD50,
                0x13EA, 0x13EC, 0x1C4C, 0x1C54);
            HQ.Code(
                0x14764, 0x14776, 0x47030, 0x4708C, 0x46ECA, 0x46F26,
                0x296A2, 0x296E0, 0x296A6, 0x296E4, 0x296F4, 0x29732,
                0x3141E, 0x3141E, 0x31422, 0x31422, 0x3140A, 0x3140A, 0x3149C, 0x3149C,
                0x3009E, 0x3009E, 0x301B6, 0x301B6, 0x30ED2, 0x30ED2, 0x314E4, 0x314E4,
                0x1A000, 0x1A000, 0x1A200, 0x1A200, 0x1A280, 0x1A280);

            // Families F3, F5, F7, F13 (other KW1281 driver layout, same 3 windows) and F4, F9 (codeblock windows 0x58000,
            // 0x64000, 0x70000; no free filler after 0x40000, routines in the filler at the end of page 0x24): fast diag only,
            // 1.9 TDI versions only. Every address found by aligning the program with the EP one (xmap2) and checked: KW1281
            // driver instruction by instruction, measuring values by the group tables, buffers by the driver set-up, free
            // area 0xC3 in every file of the family and never referenced.
            EA = new Platform();
            EA.Name = "038906019EA";
            EA.Versions = new string[,] {
                { "1037360009", "038906019EB" }, { "1037360447", "038906019DF" }, { "1037360476", "038906019BM" }, { "1037360477", "038906019EA" },
                { "1037362051", "038906019EK" }, { "1037362052", "038906019EM" }, { "1037362146", "038906019FJ" } };
            EA.DriverRanges = new int[][] { new[] { 0x41EEA, 0x41F0C }, new[] { 0x41F10, 0x41F6A }, new[] { 0x296A2, 0x29800 }, new[] { 0x29804, 0x29882 } };
            EA.DriverFingerprint = "aaaabfd5a1cf73b5510886d736d15e7a";
            EA.GroupCode = 0x4AA00; EA.StreamCode = 0x4BF00; EA.FreeEnd = 0x4BFFA;
            EA.Ram(
                0x13EA, 0x138C, 0xC032, 0xC02E, 0xC034, 0xC030, 0xC19C, 0xC168, 0xC19E, 0xC16A, 0xC1AE, 0xC178, 0xC1B8, 0xC182, 0xC270, 0xC234,
                0xC296, 0xC260, 0xC4F0, 0xC482, 0xC57E, 0xC514, 0xC5A4, 0xC540, 0xC5BE, 0xC55A, 0xC5E6, 0xC582, 0xCF5E, 0xDC10, 0xCF62, 0xDC14,
                0xD92C, 0xD92C, 0xE3FA, 0xE3D8, 0xE3FE, 0xE3DC, 0xE3FF, 0xE3DD, 0xE402, 0xE3E0, 0xE4AC, 0xE48A, 0xE558, 0xE536, 0xE562, 0xE540,
                0xE564, 0xE542, 0xE568, 0xE546, 0xE569, 0xE547, 0xE56B, 0xE549, 0xE57E, 0xE55C, 0xE57F, 0xE55D, 0xF944, 0xF944, 0xF94A, 0xF948,
                0xF956, 0xF954, 0xF978, 0xF976, 0xF97D, 0xF97B);
            EA.Bit(0xFD50, 3, 0xFD4C, 10);
            EA.Code(
                0x296A2, 0x41F0C, 0x296A6, 0x41F10, 0x3141E, 0x29800, 0x31422, 0x29804, 0x3140A, 0x297EC, 0x3149C, 0x2987E,
                0x296F4, 0x41F5E, 0x3009E, 0x28480, 0x301B6, 0x28598, 0x30ED2, 0x292B4, 0x314E4, 0x298C6);

            DS = new Platform();
            DS.Name = "038906019DS";
            DS.Versions = new string[,] {
                { "1037360044", "038906019CK" }, { "1037360072", "038906019BS" }, { "1037360449", "038906019DS" }, { "1037360450", "038906019DT" },
                { "1037360496", "038906019EH" }, { "1037360705", "038906019DS" }, { "1037360706", "038906019EH" }, { "1037360707", "038906019BN" },
                { "1037360763", "038906019CK" } };
            DS.DriverRanges = new int[][] { new[] { 0x41EEA, 0x41F0C }, new[] { 0x41F10, 0x41F6A }, new[] { 0x29658, 0x297B6 }, new[] { 0x297BA, 0x29838 } };
            DS.DriverFingerprint = "f55b8035bf788fd750972a34e408b30c";
            DS.GroupCode = 0x4AA00; DS.StreamCode = 0x4BF00; DS.FreeEnd = 0x4BFFA;
            DS.Ram(
                0x13EA, 0x138C, 0xC032, 0xC02E, 0xC034, 0xC030, 0xC19C, 0xC168, 0xC19E, 0xC16A, 0xC1AE, 0xC178, 0xC1B8, 0xC182, 0xC270, 0xC234,
                0xC296, 0xC260, 0xC4F0, 0xC482, 0xC57E, 0xC514, 0xC5A4, 0xC540, 0xC5BE, 0xC55A, 0xC5E6, 0xC582, 0xCF5E, 0xDC10, 0xCF62, 0xDC14,
                0xD92C, 0xD92C, 0xE3FA, 0xE3D8, 0xE3FE, 0xE3DC, 0xE3FF, 0xE3DD, 0xE402, 0xE3E0, 0xE4AC, 0xE48A, 0xE558, 0xE536, 0xE562, 0xE540,
                0xE564, 0xE542, 0xE568, 0xE546, 0xE569, 0xE547, 0xE56B, 0xE549, 0xE57E, 0xE55C, 0xE57F, 0xE55D, 0xF944, 0xF944, 0xF94A, 0xF948,
                0xF956, 0xF954, 0xF978, 0xF976, 0xF97D, 0xF97B);
            DS.Bit(0xFD50, 3, 0xFD4C, 10);
            DS.Code(
                0x296A2, 0x41F0C, 0x296A6, 0x41F10, 0x3141E, 0x297B6, 0x31422, 0x297BA, 0x3140A, 0x297A2, 0x3149C, 0x29834,
                0x296F4, 0x41F5E, 0x3009E, 0x28436, 0x301B6, 0x2854E, 0x30ED2, 0x2926A, 0x314E4, 0x2987C);

            FC = new Platform();
            FC.Name = "038906019FC";
            FC.Versions = new string[,] {
                { "1037360585", "038906019EF" }, { "1037362030", "038906019FC" }, { "1037362036", "038906019CG" }, { "1037362766", "038906019FC" },
                { "1037363162", "038906019FC" }, { "1037366943", "038906019LQ" } };
            FC.DriverRanges = new int[][] { new[] { 0x281EA, 0x2820C }, new[] { 0x28210, 0x2826A }, new[] { 0x2F1BE, 0x2F31C }, new[] { 0x2F320, 0x2F39E } };
            FC.DriverFingerprint = "b4acb7fa3073d1676f9621a375c1c75a";
            FC.GroupCode = 0x4AA00; FC.StreamCode = 0x4BF00; FC.FreeEnd = 0x4BFFA;
            FC.Ram(
                0x13EA, 0x13B6, 0xC032, 0xC030, 0xC034, 0xC032, 0xC19C, 0xC18E, 0xC19E, 0xC190, 0xC1AE, 0xC19E, 0xC1B8, 0xC1A8, 0xC270, 0xC25A,
                0xC296, 0xC286, 0xC4F0, 0xC4C2, 0xC57E, 0xC550, 0xC5A4, 0xC572, 0xC5BE, 0xC58C, 0xC5E6, 0xC5B4, 0xCF5E, 0xCED2, 0xCF62, 0xCED6,
                0xD92C, 0xD92C, 0xE3FA, 0xE3DC, 0xE3FE, 0xE3E0, 0xE3FF, 0xE3E1, 0xE402, 0xE3E4, 0xE4AC, 0xE48E, 0xE558, 0xE53A, 0xE562, 0xE544,
                0xE564, 0xE546, 0xE568, 0xE54A, 0xE569, 0xE54B, 0xE56B, 0xE54D, 0xE57E, 0xE560, 0xE57F, 0xE561, 0xF944, 0xF944, 0xF94A, 0xF948,
                0xF956, 0xF954, 0xF978, 0xF976, 0xF97D, 0xF97B);
            FC.Bit(0xFD50, 3, 0xFD4E, 3);
            FC.Code(
                0x296A2, 0x2820C, 0x296A6, 0x28210, 0x3141E, 0x2F31C, 0x31422, 0x2F320, 0x3140A, 0x2F308, 0x3149C, 0x2F39A,
                0x296F4, 0x2825E, 0x3009E, 0x2DF9C, 0x301B6, 0x2E0B4, 0x30ED2, 0x2EDD0, 0x314E4, 0x2F3E2);

            AF = new Platform();
            AF.Name = "038906019AF";
            AF.Versions = new string[,] {
                { "1037352972", "038906019AF" }, { "1037354466", "038906019AF" } };
            AF.DriverRanges = new int[][] { new[] { 0x46B06, 0x46B28 }, new[] { 0x46B2C, 0x46B86 }, new[] { 0x312C0, 0x3141E }, new[] { 0x31422, 0x314A0 } };
            AF.DriverFingerprint = "1457f49312044306a3a5d7330a3428bc";
            AF.GroupCode = 0x4B800; AF.StreamCode = 0x4BF00; AF.FreeEnd = 0x4BFFA;
            AF.Ram(
                0x13EA, 0x1360, 0xC032, 0xC02E, 0xC034, 0xC030, 0xC19C, 0xC146, 0xC19E, 0xC148, 0xC1AE, 0xC156, 0xC1B8, 0xC160, 0xC270, 0xC210,
                0xC296, 0xC238, 0xC4F0, 0xC440, 0xC57E, 0xC4D2, 0xC5A4, 0xC4FE, 0xC5BE, 0xC518, 0xC5E6, 0xC540, 0xCF5E, 0xDC0E, 0xCF62, 0xDC12,
                0xD92C, 0xD92C, 0xE3FA, 0xE3C6, 0xE3FE, 0xE3CA, 0xE3FF, 0xE3CB, 0xE402, 0xE3CE, 0xE4AC, 0xE478, 0xE558, 0xE524, 0xE562, 0xE52E,
                0xE564, 0xE530, 0xE568, 0xE534, 0xE569, 0xE535, 0xE56B, 0xE537, 0xE57E, 0xE54A, 0xE57F, 0xE54B, 0xF944, 0xF944, 0xF94A, 0xF948,
                0xF956, 0xF956, 0xF978, 0xF978, 0xF97D, 0xF97D);
            AF.Bit(0xFD50, 3, 0xFD4C, 10);
            AF.Code(
                0x296A2, 0x46B28, 0x296A6, 0x46B2C, 0x3141E, 0x3141E, 0x31422, 0x31422, 0x3140A, 0x3140A, 0x3149C, 0x3149C,
                0x296F4, 0x46B7A, 0x3009E, 0x3009E, 0x301B6, 0x301B6, 0x30ED2, 0x30ED2, 0x314E4, 0x314E4);

            CJ = new Platform();
            CJ.Name = "038906019CJ";
            CJ.Versions = new string[,] {
                { "1037352904", "038906019CD" }, { "1037352930", "038906019CJ" }, { "1037352976", "038906019BK" }, { "1037354204", "038906019AQ" },
                { "1037354276", "038906019AB" }, { "1037354298", "038906019AR" }, { "1037354301", "038906019CL" }, { "1037354372", "038906019CC" },
                { "1037354456", "038906019AJ" }, { "1037354457", "038906019BK" }, { "1037354461", "038906019CJ" }, { "1037354462", "038906019J" },
                { "1037354609", "038906019CC" }, { "1037354613", "038906019AR" }, { "1037354614", "038906019AJ" }, { "1037360004", "038906019AQ" },
                { "1037360459", "038906019ET" } };
            CJ.DriverRanges = new int[][] { new[] { 0x21DEC, 0x21E0E }, new[] { 0x21E12, 0x21E54 }, new[] { 0x1E51C, 0x1E67A }, new[] { 0x1E67E, 0x1E6FC } };
            CJ.DriverFingerprint = "df1901cc7635e1b951139532f823660c";
            CJ.Checksum = ChecksumType.VAG_EDC15P_V41V2;
            CJ.GroupCode = 0x13400; CJ.StreamCode = 0x13EC0; CJ.FreeEnd = 0x13FC0;
            CJ.Windows = new int[] { 0x58000, 0x64000, 0x70000 };
            CJ.Ram(
                0x13EA, 0x1308, 0xC032, 0xC02E, 0xC034, 0xC030, 0xC19C, 0xC132, 0xC19E, 0xC134, 0xC1AE, 0xC13C, 0xC1B8, 0xC146, 0xC270, 0xC1F6,
                0xC296, 0xC21E, 0xC4F0, 0xC524, 0xC57E, 0xC45E, 0xC5A4, 0xC48A, 0xC5BE, 0xC4C8, 0xC5E6, 0xC4CA, 0xCF5E, 0xCD6E, 0xCF62, 0xCD72,
                0xD92C, 0xDB88, 0xE3FA, 0xE396, 0xE3FE, 0xE39A, 0xE3FF, 0xE39B, 0xE402, 0xE39E, 0xE4AC, 0xE448, 0xE558, 0xE4F4, 0xE562, 0xE4FC,
                0xE564, 0xE4FE, 0xE568, 0xE502, 0xE569, 0xE503, 0xE56B, 0xE505, 0xE57E, 0xE518, 0xE57F, 0xE519, 0xF944, 0xF944, 0xF94A, 0xF948,
                0xF956, 0xF954, 0xF978, 0xF988, 0xF97D, 0xF98D);
            CJ.Bit(0xFD50, 3, 0xFD48, 5);
            CJ.Code(
                0x296A2, 0x21E0E, 0x296A6, 0x21E12, 0x3141E, 0x1E67A, 0x31422, 0x1E67E, 0x3140A, 0x1E666, 0x3149C, 0x1E6F8,
                0x296F4, 0x21E48, 0x3009E, 0x1D394, 0x301B6, 0x1D480, 0x30ED2, 0x1E130, 0x314E4, 0x1E740);

            AR = new Platform();
            AR.Name = "038906019AR";
            AR.Versions = new string[,] {
                { "1037352270", "038906019AR" } };
            AR.DriverRanges = new int[][] { new[] { 0x21DEC, 0x21E0E }, new[] { 0x21E12, 0x21E54 }, new[] { 0x1DD18, 0x1DE76 }, new[] { 0x1DE7A, 0x1DEF8 } };
            AR.DriverFingerprint = "6a2bf7482cad15fa669d6ea12f25c222";
            AR.Checksum = ChecksumType.VAG_EDC15P_V41V2;
            AR.GroupCode = 0x13400; AR.StreamCode = 0x13EC0; AR.FreeEnd = 0x13FC0;
            AR.Windows = new int[] { 0x58000, 0x64000, 0x70000 };
            AR.Ram(
                0x13EA, 0x12D0, 0xC032, 0xC02E, 0xC034, 0xC030, 0xC19C, 0xC132, 0xC19E, 0xC134, 0xC1AE, 0xC13C, 0xC1B8, 0xC146, 0xC270, 0xC1F6,
                0xC296, 0xC21A, 0xC4F0, 0xC518, 0xC57E, 0xC452, 0xC5A4, 0xC47E, 0xC5BE, 0xC4BC, 0xC5E6, 0xC4BE, 0xCF5E, 0xCD64, 0xCF62, 0xCD68,
                0xD92C, 0xDB88, 0xE3FA, 0xE392, 0xE3FE, 0xE396, 0xE3FF, 0xE397, 0xE402, 0xE39A, 0xE4AC, 0xE444, 0xE558, 0xE4F0, 0xE562, 0xE4F8,
                0xE564, 0xE4FA, 0xE568, 0xE4FE, 0xE569, 0xE4FF, 0xE56B, 0xE501, 0xE57E, 0xE514, 0xE57F, 0xE515, 0xF944, 0xF944, 0xF94A, 0xF948,
                0xF956, 0xF954, 0xF978, 0xF988, 0xF97D, 0xF98D);
            AR.Bit(0xFD50, 3, 0xFD48, 5);
            AR.Code(
                0x296A2, 0x21E0E, 0x296A6, 0x21E12, 0x3141E, 0x1DE76, 0x31422, 0x1DE7A, 0x3140A, 0x1DE62, 0x3149C, 0x1DEF4,
                0x296F4, 0x21E48, 0x3009E, 0x1CB90, 0x301B6, 0x1CC7C, 0x30ED2, 0x1D92C, 0x314E4, 0x1DF3C);
            Platforms = new Platform[] { EP, LA, KE, HQ, EA, DS, FC, AF, CJ, AR };
        }

        /// <summary>Codeblock DPP0 windows (file) of pages 34 / 38 / 3C; the leading page is window - 0x4000.</summary>
        public static readonly int[] Windows = { 0x50000, 0x60000, 0x70000 };
        public static readonly int[] Pages = { 0x34, 0x38, 0x3C };
        const int IdPointer = 0x1002;                      // DPP0 word: address of the codeblock number byte (VAGEDCSuite "codeblock n")

        public class CodeBlock { public int Window, Page, Id; }

        public static string SwOf(byte[] file) { return Encoding.ASCII.GetString(file, SwOffset, 10); }

        static string PartOf(Platform p, string sw)
        {
            for (int i = 0; i < p.Versions.GetLength(0); i++) if (p.Versions[i, 0] == sw) return p.Versions[i, 1];
            return null;
        }

        /// <summary>"038906019EP SW 1037362631" style label, or null for another software.</summary>
        public static string Label(byte[] file)
        {
            if (file.Length != 0x80000) return null;
            string sw = SwOf(file);
            foreach (Platform p in Platforms)
            {
                string pn = PartOf(p, sw);
                if (pn != null) return pn + " SW " + sw;
            }
            return null;
        }

        static string Fingerprint(byte[] file, int[][] ranges)
        {
            var all = new List<byte>();
            foreach (int[] r in ranges) for (int i = r[0]; i < r[1]; i++) all.Add(file[i]);
            byte[] h = System.Security.Cryptography.MD5.Create().ComputeHash(all.ToArray());
            var hex = new StringBuilder();
            foreach (byte b in h) hex.Append(b.ToString("x2"));
            return hex.ToString();
        }

        /// <summary>The platform of a supported 512 KB software, or ArgumentException with the reason.</summary>
        public static Platform Of(byte[] file)
        {
            if (file.Length != 0x80000) throw new ArgumentException("not a 512 KB EDC15 file");
            string sw = SwOf(file);
            foreach (Platform p in Platforms)
            {
                if (PartOf(p, sw) == null) continue;
                if (Fingerprint(file, p.DriverRanges) != p.DriverFingerprint)
                    throw new ArgumentException("software " + sw + ": the KW1281 driver code differs from the " + p.Name + " one");
                return p;
            }
            throw new ArgumentException("software " + sw + " is not supported: the patches know the 038906019EP family (EP, HJ, HK, HH, AT, "
                + "FE, FG, FP, GQ...), the 038906019LA family (LA, KG, KJ, LC, LJ, LM, MS, NA..NT, PA, PB, 045906019B*, CA), the 038906019KE family "
                + "(KE, KH, KB, KP, BH, LA SW 1037366587), the 038906019HQ family (HQ, HR, HT, AG, FS, JM) and, for the fast diag only, "
                + "the 1.9 TDI 038906019 EA (EA, EB, DF, BM, EK, EM, FJ), DS (DS, DT, CK, BS, EH, BN), FC (FC, EF, CG, LQ), AF, "
                + "CJ (CJ, AJ, AQ, AR, BK, CC, CD, CL, AB, J, ET) and AR SW 1037352270 families, see the docs");
        }

        /// <summary>Of(file), or null instead of the exception.</summary>
        public static Platform TryOf(byte[] file)
        {
            try { return Of(file); }
            catch (ArgumentException) { return null; }
        }

        /// <summary>Throws ArgumentException unless the file is a supported software (see Of).</summary>
        public static void Check(byte[] file) { Of(file); }

        /// <summary>A codeblock whose leading page starts with 0xC3 filler is unused.</summary>
        public static bool Empty(byte[] file, int window)
        {
            int start = window - 0x4000;
            for (int i = 0; i < 0x100; i++) if (file[start + i] != 0xC3) return false;
            return true;
        }

        /// <summary>The used codeblocks, in page order. Id = the byte at [window + 0x1002] (0x1C4C in the EP, 0x1CE6 in the LA).</summary>
        public static List<CodeBlock> CodeBlocks(byte[] file)
        {
            var l = new List<CodeBlock>();
            for (int i = 0; i < Windows.Length; i++)
            {
                if (Empty(file, Windows[i])) continue;
                CodeBlock c = new CodeBlock();
                int id = file[Windows[i] + IdPointer] | file[Windows[i] + IdPointer + 1] << 8;
                c.Window = Windows[i]; c.Page = Pages[i]; c.Id = id < 0x4000 ? file[Windows[i] + id] : 0;
                l.Add(c);
            }
            return l;
        }
    }
}

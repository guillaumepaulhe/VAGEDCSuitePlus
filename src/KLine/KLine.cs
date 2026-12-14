// K-line access to a VAG ECU through a KKL (FTDI "409.1") cable: 5-baud / fast init,
// KW1281 and KWP2000 dialogs, measuring blocks. Read only: no service here writes to the ECU.
// .NET 3.5 / C# 3, no dependency on the rest of the suite, so it can be added to VAGSuite.csproj as is.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace VAGSuite.KLine
{
    public class KLineException : Exception
    {
        /// <summary>True when the ECU stopped answering (link lost), false for a refusal or a bad frame.</summary>
        public readonly bool NoAnswer;
        /// <summary>True when the 5-baud wake-up got no sync byte 55 (no answer, or another baud rate).</summary>
        public bool WakeUp;

        /// <summary>True when the session is still in step with the ECU (a refused group, a block of another size than
        /// the vars file): the next request can follow. Any other error (cable echo, complement, block end, unexpected
        /// block) leaves the ECU and the PC out of step: the live reader then reconnects.</summary>
        public bool InSync;

        public static KLineException Refusal(string message) { var e = new KLineException(message); e.InSync = true; return e; }

        public KLineException(string message) : base(message) { }
        public KLineException(string message, bool noAnswer) : base(message) { NoAnswer = noAnswer; }
    }

    /// <summary>Serial port + cable echo + wake-up. One byte at a time, every byte traced.</summary>
    public class KLineLink : IDisposable
    {
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);

        readonly SerialPort port;
        readonly Stopwatch clock = Stopwatch.StartNew();
        int pending = -1;

        /// <summary>The KKL cable reads back every byte it sends. Detected during the init.</summary>
        public bool Echo = true;
        public Action<string> Trace;
        public int Baud { get { return port.BaudRate; } set { port.BaudRate = value; } }

        public KLineLink(string portName, int baud, bool dtr, bool rts)
        {
            port = new SerialPort(portName, baud, Parity.None, 8, StopBits.One);
            port.Handshake = Handshake.None;
            port.ReadTimeout = 1000;
            port.WriteTimeout = 1000;
            port.Open();
            port.DtrEnable = dtr;
            port.RtsEnable = rts;
            port.BreakState = false;
            timeBeginPeriod(1);
        }

        public void Dispose()
        {
            timeEndPeriod(1);
            try { port.BreakState = false; } catch { }
            try { port.Close(); } catch { }
        }

        public double Now { get { return clock.Elapsed.TotalMilliseconds; } }

        void Log(string s)
        {
            if (Trace != null) Trace(Now.ToString("0.0").PadLeft(9) + "  " + s);
        }

        public static string Hex(IEnumerable<byte> bytes)
        {
            var sb = new StringBuilder();
            foreach (byte b in bytes) { if (sb.Length > 0) sb.Append(' '); sb.Append(b.ToString("X2")); }
            return sb.ToString();
        }

        public void Discard()
        {
            pending = -1;
            port.DiscardInBuffer();
        }

        /// <summary>Like ReadByte, but a timeout returns false instead of throwing.</summary>
        public bool TryReadByte(int timeoutMs, out byte b)
        {
            b = 0;
            if (pending >= 0) { b = (byte)pending; pending = -1; return true; }
            port.ReadTimeout = timeoutMs;
            try
            {
                b = (byte)port.ReadByte();
                Log("RX " + b.ToString("X2"));
                return true;
            }
            catch (TimeoutException)
            {
                Log("RX nothing within " + timeoutMs + " ms");
                return false;
            }
        }

        public byte ReadByte(int timeoutMs)
        {
            if (pending >= 0) { byte p = (byte)pending; pending = -1; return p; }
            port.ReadTimeout = timeoutMs;
            try
            {
                byte b = (byte)port.ReadByte();
                Log("RX " + b.ToString("X2"));
                return b;
            }
            catch (TimeoutException)
            {
                Log("RX timeout (" + timeoutMs + " ms)");
                throw new KLineException("no answer from the ECU within " + timeoutMs + " ms", true);
            }
        }

        public void WriteByte(byte b)
        {
            Log("TX " + b.ToString("X2"));
            port.Write(new byte[] { b }, 0, 1);
            if (!Echo) return;
            byte e = ReadByte(300);
            if (e != b) throw new KLineException("cable echo " + e.ToString("X2") + " instead of " + b.ToString("X2"));
        }

        /// <summary>Writes a whole frame at once, then drains its echo (no round trip per byte).</summary>
        public void WriteFrame(byte[] frame)
        {
            Log("TX " + Hex(frame));
            port.Write(frame, 0, frame.Length);
            if (!Echo) return;
            for (int i = 0; i < frame.Length; i++)
            {
                byte e = ReadByte(300);
                if (e != frame[i]) throw new KLineException("cable echo " + e.ToString("X2") + " instead of " + frame[i].ToString("X2"));
            }
        }

        void WaitUntil(double t)
        {
            while (true)
            {
                double left = t - Now;
                if (left <= 0) return;
                if (left > 2) Thread.Sleep(1); else Thread.SpinWait(100);
            }
        }

        public void SpinFor(double ms) { WaitUntil(Now + ms); }

        public static void Sleep(int ms) { Thread.Sleep(ms); }

        /// <summary>
        /// ISO 9141 5-baud init: the address goes out at 5 bit/s (7 bits + odd parity) by holding
        /// the line low with the break signal. Returns the keyword (1281 = KW1281, 2000..2031 = KWP2000).
        /// </summary>
        public int SlowInit(byte address, bool evenParity)
        {
            Log("5-baud init, address " + address.ToString("X2") + (evenParity ? " even" : " odd") + " parity" + ", port " + port.PortName + " at " + port.BaudRate);
            port.BreakState = false;
            Sleep(300);                          // W5: line idle before the address

            var bits = new List<bool>();         // false = low
            bits.Add(false);                     // start bit
            int ones = 0;
            for (int i = 0; i < 7; i++) { bool one = ((address >> i) & 1) != 0; bits.Add(one); if (one) ones++; }
            bits.Add(evenParity ? ones % 2 == 1 : ones % 2 == 0);   // parity bit: odd -> KW1281, even -> KWP2000 (EDC15)
            double t = Now;
            foreach (bool one in bits)
            {
                port.BreakState = !one;
                t += 200;
                WaitUntil(t);
            }
            port.BreakState = false;             // stop bit (200 ms high), the ECU answers 20-300 ms after it
            Sleep(20);
            Discard();                           // bytes read while the line was held low

            byte sync = 0;
            double deadline = Now + 1200;
            while (true)
            {
                int left = (int)(deadline - Now);
                if (left <= 0)
                {
                    var e = new KLineException("no sync byte at " + port.BaudRate + " baud: the ECU did not wake up (ignition on? right COM port? cable DTR/RTS?)");
                    e.WakeUp = true;
                    throw e;
                }
                sync = ReadByte(left);
                if (sync != 0x00) break;         // late break garbage
            }
            if (sync != 0x55)
            {
                var e = new KLineException("sync byte " + sync.ToString("X2") + " instead of 55: the ECU answers at another speed than "
                    + port.BaudRate + " (try 9600 / 10400)");
                e.WakeUp = true;
                throw e;
            }

            byte kb1 = ReadByte(500);
            byte kb2 = ReadByte(500);
            int keyword = ((kb2 & 0x7F) << 7) | (kb1 & 0x7F);
            Log("keyword bytes " + kb1.ToString("X2") + " " + kb2.ToString("X2") + " = KW" + keyword);

            Sleep(30);                           // W4: 25-50 ms before the inverted KB2
            byte inv = (byte)~kb2;
            Log("TX " + inv.ToString("X2") + " (inverted KB2)");
            port.Write(new byte[] { inv }, 0, 1);
            // The first byte back tells whether the cable echoes.
            byte first = ReadByte(1000);
            if (first == inv) { Echo = true; Log("cable echo: yes"); }
            else { Echo = false; pending = first; Log("cable echo: no"); }

            if (keyword != 1281)
            {
                // KWP2000 after a 5-baud init: the ECU confirms with the inverted address.
                byte a = ReadByte(1000);
                byte sent = (byte)(address | (bits[8] ? 0x80 : 0));   // the address as sent, parity bit included
                if (a != (byte)~sent && a != (byte)~address)
                    throw new KLineException("inverted address " + a.ToString("X2") + " instead of " + ((byte)~sent).ToString("X2"));
            }
            return keyword;
        }

        /// <summary>ISO 14230 fast init: 25 ms low, 25 ms high, then StartCommunication. 10400 baud only.</summary>
        public void FastInitLowHigh()
        {
            Log("fast init (25 ms low / 25 ms high)");
            port.BreakState = false;
            Sleep(300);
            double t = Now;
            port.BreakState = true;
            WaitUntil(t + 25);
            port.BreakState = false;
            Discard();
            WaitUntil(t + 50);
        }
    }

    /// <summary>One measuring-block value: formula id and its two bytes, decoded like VCDS.</summary>
    public struct MeasuredValue
    {
        public byte Formula, A, B;
        public double Value;
        public string Unit;
        public bool Known;
        /// <summary>Channel name when the value has its own (fast group); null = "ggg.n".</summary>
        public string Name;

        public override string ToString()
        {
            if (Known) return Math.Round(Value, 3).ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + Unit;
            return "f" + Formula.ToString("X2") + " " + A.ToString("X2") + " " + B.ToString("X2");
        }

        public static List<MeasuredValue> FromTriplets(byte[] d, int offset)
        {
            var list = new List<MeasuredValue>();
            for (int i = offset; i + 2 < d.Length; i += 3) list.Add(Decode(d[i], d[i + 1], d[i + 2]));
            return list;
        }

        public static MeasuredValue Decode(byte f, byte a, byte b)
        {
            var v = new MeasuredValue();
            v.Formula = f; v.A = a; v.B = b; v.Known = true; v.Unit = "";
            switch (f)
            {
                case 0x01: v.Value = 0.2 * a * b; v.Unit = "/min"; break;
                case 0x02: v.Value = a * 0.002 * b; v.Unit = "%"; break;
                case 0x03: v.Value = 0.002 * a * b; v.Unit = "deg"; break;
                case 0x04: v.Value = Math.Abs(b - 127) * 0.01 * a; v.Unit = b > 127 ? "ATDC" : "BTDC"; break;
                case 0x05: v.Value = a * (b - 100) * 0.1; v.Unit = "degC"; break;
                case 0x06: v.Value = 0.001 * a * b; v.Unit = "V"; break;
                case 0x07: v.Value = 0.01 * a * b; v.Unit = "km/h"; break;
                case 0x08: v.Value = 0.1 * a * b; break;
                case 0x0C: v.Value = 0.001 * a * b; v.Unit = "Ohm"; break;
                case 0x0F: v.Value = 0.01 * a * b; v.Unit = "ms"; break;
                case 0x12: v.Value = 0.04 * a * b; v.Unit = "mbar"; break;
                case 0x17: v.Value = b * a / 256.0; v.Unit = "%"; break;
                case 0x27: v.Value = b / 256.0 * a; v.Unit = "mg/str"; break;
                case 0x33: v.Value = (b - 128) / 255.0 * a; v.Unit = "mg/str"; break;
                case 0x21: v.Value = a != 0 ? b * 100.0 / a : 100.0 * b; v.Unit = "%"; break;
                case 0x14: v.Value = a * (b - 128) / 128.0; v.Unit = "%"; break;
                case 0x22: v.Value = (b - 128) * 0.01 * a; v.Unit = "degKW"; break;
                case 0x31: v.Value = b / 4.0 * a * 0.1; v.Unit = "mg/str"; break;
                default: v.Known = false; break;
            }
            return v;
        }
    }

    public interface IKLineSession : IDisposable
    {
        string Protocol { get; }
        List<string> Identify();
        List<MeasuredValue> ReadGroup(byte group);
        void KeepAlive();
    }

    /// <summary>KW1281: blocks of bytes, each byte acknowledged by its complement.</summary>
    public class Kw1281Session : IKLineSession
    {
        readonly KLineLink link;
        byte counter;
        List<string> wakeIdent;

        public string Protocol { get { return "KW1281"; } }

        public Kw1281Session(KLineLink link)
        {
            this.link = link;
            // After the wake-up the ECU sends its identification on its own.
            wakeIdent = ReadIdentBlocks();
        }

        byte[] ReceiveBlock(out byte title)
        {
            byte len = link.ReadByte(2000);
            link.WriteByte((byte)~len);
            var body = new byte[len];
            for (int i = 0; i < len; i++)
            {
                body[i] = link.ReadByte(500);
                if (i < len - 1) link.WriteByte((byte)~body[i]);
            }
            if (len < 3 || body[len - 1] != 0x03) throw new KLineException("bad KW1281 block end");
            counter = body[0];
            title = body[1];
            var data = new byte[len - 3];
            Array.Copy(body, 2, data, 0, data.Length);
            return data;
        }

        void SendBlock(byte title, params byte[] data)
        {
            FinishContinuous();
            counter++;
            var blk = new List<byte>();
            blk.Add((byte)(data.Length + 3));
            blk.Add(counter);
            blk.Add(title);
            blk.AddRange(data);
            blk.Add(0x03);
            for (int i = 0; i < blk.Count; i++)
            {
                link.WriteByte(blk[i]);
                if (i < blk.Count - 1)
                {
                    byte c = link.ReadByte(500);
                    if (c != (byte)~blk[i]) throw new KLineException("KW1281 complement " + c.ToString("X2") + " instead of " + ((byte)~blk[i]).ToString("X2"));
                }
            }
        }

        List<string> ReadIdentBlocks()
        {
            var lines = new List<string>();
            var enc = Encoding.GetEncoding(1252);
            while (true)
            {
                byte title;
                byte[] d = ReceiveBlock(out title);
                if (title == 0x09) return lines;            // ACK: our turn
                if (title == 0xF6) lines.Add(enc.GetString(d).Trim());
                SendBlock(0x09);
            }
        }

        /// <summary>
        /// Stored fault codes: block 07 (read all), answers FC of 3-byte records (VAG code high, low, status),
        /// each acknowledged, until the ECU's ACK 09. FFFF / 88 = no fault. Same as kw1281test ReadFaultCodes.
        /// Status: bits 0-6 = fault type, bit 7 = intermittent (VCDS "tt-10").
        /// </summary>
        public List<int[]> ReadFaultCodes()
        {
            SendBlock(0x07);
            return ReceiveFaultCodes();
        }

        /// <summary>Block 05 (clear all fault codes); returns the codes still stored (same answer as 07).</summary>
        public List<int[]> ClearFaultCodes()
        {
            SendBlock(0x05);
            return ReceiveFaultCodes();
        }

        List<int[]> ReceiveFaultCodes()
        {
            var list = new List<int[]>();
            while (true)
            {
                byte title;
                byte[] d = ReceiveBlock(out title);
                if (title == 0x09) return list;
                if (title == 0x0A) throw new KLineException("fault codes refused (NAK)");
                if (title != 0xFC) throw new KLineException("unexpected block " + title.ToString("X2") + " for the fault codes");
                for (int i = 0; i + 2 < d.Length; i += 3)
                {
                    int code = d[i] << 8 | d[i + 1];
                    if (code == 0xFFFF && d[i + 2] == 0x88) continue;
                    list.Add(new int[] { code, d[i + 2] });
                }
                SendBlock(0x09);
            }
        }

        public List<string> Identify()
        {
            if (wakeIdent != null) { var w = wakeIdent; wakeIdent = null; return w; }
            SendBlock(0x00);                                // ReadIdent
            return ReadIdentBlocks();
        }

        /// <summary>
        /// Custom fast groups of a patched ECU (null = none). When set, reading one of its group numbers
        /// decodes the raw RAM bytes of the answer with it instead of formula triplets.
        /// </summary>
        public FastGroup Fast;

        /// <summary>
        /// Fast groups of an ECU with the rea-edc15p "option C" patch stream their answer block without
        /// waiting for the tester's complements. null = not known yet: the first fast-group answer tells
        /// (after the length byte, the next byte comes within a few ms without a complement, or not).
        /// </summary>
        public bool? StreamedFastGroups;

        /// <summary>
        /// Fast groups of an ECU with the rea-edc15p "option 3" patch answer again by themselves after each
        /// answer, except when (answer counter &amp; 0x3E) == 0: then the ECU waits for the tester as usual.
        /// null = not known yet: after the first streamed answer that is not such a "stop" answer, the next
        /// length byte arrives without a request (true) or nothing comes within 150 ms (false).
        /// </summary>
        public bool? ContinuousFastGroups;

        /// <summary>The ECU is going to send the next answer of this group without a request (option 3).</summary>
        bool continuing;
        byte continuingGroup;
        /// <summary>A continuous read failed: the ECU may still be streaming; wait for silence before sending.</summary>
        bool resync;

        /// <summary>Next answer of a continuing group: true with the data, false if the ECU sent nothing
        /// (not an option 3 ECU: it waits for a request).</summary>
        bool NextContinuousBlock(out byte[] data, out byte title)
        {
            continuing = false;
            byte len;
            if (!link.TryReadByte(ContinuousFastGroups == true ? 2000 : 150, out len))
            {
                if (ContinuousFastGroups == true) throw new KLineException("continuous fast group: no next answer", true);
                ContinuousFastGroups = false;
                data = null; title = 0;
                return false;
            }
            ContinuousFastGroups = true;
            resync = true;                                   // cleared once the block is read completely
            data = ReceiveFastBlock(out title, len);
            resync = false;
            return true;
        }

        void AfterFastBlock(byte group)
        {
            continuing = StreamedFastGroups == true && ContinuousFastGroups != false && (counter & 0x3E) != 0;
            continuingGroup = group;
        }

        /// <summary>Before any request: read the remaining continuous answers (at most 31, ~2 s), or after a
        /// failed one wait until the line is silent (an option 3 ECU pauses ~16 ms between answers, and
        /// waits 1.14 s for the tester after a stop answer).</summary>
        void FinishContinuous()
        {
            if (resync)
            {
                resync = false;
                continuing = false;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                byte b;
                while (link.TryReadByte(100, out b) && sw.ElapsedMilliseconds < 4000) { }
                return;
            }
            while (continuing)
            {
                byte[] d; byte t;
                if (!NextContinuousBlock(out d, out t)) break;
                AfterFastBlock(continuingGroup);
            }
        }

        /// <summary>Answer block of a fast group: streamed (option C) or standard, detected once.</summary>
        byte[] ReceiveFastBlock(out byte title) { return ReceiveFastBlock(out title, -1); }

        byte[] ReceiveFastBlock(out byte title, int lengthByte)
        {
            byte len = lengthByte >= 0 ? (byte)lengthByte : link.ReadByte(2000);
            var body = new byte[len];
            int start = 0;
            if (StreamedFastGroups != false)
            {
                // The ECU waits ~55 ms for a complement: 25 ms of silence still allows the standard answer.
                byte b;
                if (link.TryReadByte(StreamedFastGroups == true ? 200 : 25, out b)) { StreamedFastGroups = true; body[0] = b; start = 1; }
                else if (StreamedFastGroups == true) throw new KLineException("streamed fast group: block stopped after its length byte", true);
                else StreamedFastGroups = false;
            }
            if (StreamedFastGroups == true)
            {
                for (int i = start; i < len; i++) body[i] = link.ReadByte(200);
                link.SpinFor(5);                            // >= 2 ECU ticks: the ETX echo window
            }
            else
            {
                link.WriteByte((byte)~len);
                for (int i = 0; i < len; i++)
                {
                    body[i] = link.ReadByte(500);
                    if (i < len - 1) link.WriteByte((byte)~body[i]);
                }
            }
            if (len < 3 || body[len - 1] != 0x03) throw new KLineException("bad KW1281 block end");
            counter = body[0];
            title = body[1];
            var data = new byte[len - 3];
            Array.Copy(body, 2, data, 0, data.Length);
            return data;
        }

        public List<MeasuredValue> ReadGroup(byte group)
        {
            bool fast = Fast != null && Fast.Has(group);
            byte title = 0;
            byte[] d = null;
            if (fast && continuing && continuingGroup == group && !resync)
            {
                try { if (!NextContinuousBlock(out d, out title)) d = null; }
                catch { resync = true; throw; }
            }
            if (d == null)
            {
                SendBlock(0x29, group);
                try { d = fast ? ReceiveFastBlock(out title) : ReceiveBlock(out title); }
                catch { if (fast && ContinuousFastGroups == true) resync = true; throw; }
            }
            if (fast) AfterFastBlock(group);
            if (title == 0xE7 && fast) return Fast.Decode(group, d);
            if (title == 0xE7) return MeasuredValue.FromTriplets(d, 0);
            if (title == 0x0A) throw KLineException.Refusal("group " + group + " refused (NAK)");
            throw new KLineException("unexpected block " + title.ToString("X2") + " for group " + group);
        }

        /// <summary>
        /// KW1281 ReadRam (block 01: count, address high, low). Returns the bytes (answer FE),
        /// or null when the ECU refuses (NAK 0A, typically: needs a login).
        /// </summary>
        public byte[] ReadRam(ushort address, byte count)
        {
            SendBlock(0x01, count, (byte)(address >> 8), (byte)address);
            byte title;
            byte[] d = ReceiveBlock(out title);
            if (title == 0xFE) return d;
            if (title == 0x0A) return null;
            throw new KLineException("ReadRam " + address.ToString("X4") + ": unexpected block " + title.ToString("X2") + " [" + KLineLink.Hex(d) + "]");
        }

        /// <summary>
        /// Fast read-memory command (custom block title 0x30 added by edc15-eoi/patch_fastlog.py,
        /// see docs/fastlog-command.md). Returns the <paramref name="count"/> RAM bytes starting at
        /// <paramref name="address"/> in one block, or null when the ECU refuses (NAK 0A: a stock
        /// ECU without the patch, or a count past the buffer). Request data is [addr_lo, addr_hi,
        /// count] (addr little-endian); the reply payload is [pad 0x00][count bytes].
        /// </summary>
        public byte[] ReadMemoryFast(ushort address, byte count)
        {
            SendBlock(0x30, (byte)address, (byte)(address >> 8), count);
            byte title;
            byte[] d = ReceiveBlock(out title);
            if (title == 0x0A) return null;
            if (title != 0x30)
                throw new KLineException("ReadMemoryFast " + address.ToString("X4") + ": unexpected block "
                    + title.ToString("X2") + " [" + KLineLink.Hex(d) + "]");
            int n = Math.Min(count, Math.Max(0, d.Length - 1));   // d[0] is the pad byte, skip it
            var mem = new byte[n];
            if (n > 0) Array.Copy(d, 1, mem, 0, n);
            return mem;
        }

        public void KeepAlive()
        {
            SendBlock(0x09);
            byte title;
            ReceiveBlock(out title);
        }

        public void Dispose()
        {
            try { SendBlock(0x06); } catch { }              // EndOutput
        }
    }

    /// <summary>
    /// Fast group of the rea-edc15p "fastdiag" patch (EDC15P 038906019EP, SW 1037362631): the custom
    /// group 96 answers one E7 block of raw RAM, word variables little-endian then byte variables,
    /// in the order of the vars file used to build the patch (fastdiag_vars.txt).
    /// File lines: "F94A w name [| unit [| factor offset]]", '#' starts a comment. Variables before any
    /// "[n]" header are group 96 (a "[n]" header can still add another group if ever needed).
    /// Value = raw * factor + offset; words are signed (the ECU reads them with ASHR, 0B:D1FA).
    /// No scaling: the raw value, unit "raw".
    /// </summary>
    public class FastGroup
    {
        public class Var
        {
            public byte Group;
            /// <summary>RAM address in the 038906019EP program (the patch translates it), or 0 when Slot is set.</summary>
            public ushort Address;
            /// <summary>"4.2" for a variable written "g4.2": the RAM of measuring block 4 value 2 in the patched program.</summary>
            public string Slot;
            public bool Word;
            public string Name, Unit;
            public double Factor = 1, Offset = 0;
        }

        public const byte DefaultNumber = 0x60;
        /// <summary>The custom groups, in file order.</summary>
        public readonly List<byte> Numbers = new List<byte>();
        /// <summary>All variables, in file order.</summary>
        public readonly List<Var> Vars = new List<Var>();
        public string Path;

        public bool Has(byte group) { return Numbers.Contains(group); }

        public List<Var> VarsOf(byte group)
        {
            return Vars.FindAll(delegate(Var v) { return v.Group == group; });
        }

        public int DataLength(byte group)
        {
            int n = 0;
            foreach (Var v in VarsOf(group)) n += v.Word ? 2 : 1;
            return n;
        }

        public static FastGroup Load(string path)
        {
            var g = new FastGroup();
            g.Path = path;
            int lineNo = 0;
            int current = -1;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            foreach (string raw in System.IO.File.ReadAllLines(path))
            {
                lineNo++;
                string line = raw;
                int hash = line.IndexOf('#');
                if (hash >= 0) line = line.Substring(0, hash);
                string unit = "raw";
                double factor = 1, offset = 0;
                string[] bars = line.Split('|');
                line = bars[0].Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("["))
                {
                    int n;
                    if (!line.EndsWith("]") || !int.TryParse(line.Substring(1, line.Length - 2).Trim(), out n) || n < 0x56 || n > 0x7C || n == 0x64)
                        throw new FormatException(path + " line " + lineNo + ": expected a group \"[86..124]\" (not 100)");
                    if (g.Numbers.Contains((byte)n)) throw new FormatException(path + " line " + lineNo + ": group " + n + " twice");
                    current = n;
                    g.Numbers.Add((byte)n);
                    continue;
                }
                if (bars.Length > 1) unit = bars[1].Trim();
                if (bars.Length > 2)
                {
                    string[] fo = bars[2].Split(new char[] { ' ', '	' }, StringSplitOptions.RemoveEmptyEntries);
                    if (fo.Length != 2 || !double.TryParse(fo[0], System.Globalization.NumberStyles.Float, inv, out factor)
                        || !double.TryParse(fo[1], System.Globalization.NumberStyles.Float, inv, out offset))
                        throw new FormatException(path + " line " + lineNo + ": expected \"| unit | factor offset\"");
                }
                string[] p = line.Split(new char[] { ' ', '	' }, StringSplitOptions.RemoveEmptyEntries);
                ushort addr = 0;
                string kind = p.Length > 1 ? p[1].ToLowerInvariant() : "";
                System.Text.RegularExpressions.Match slot = System.Text.RegularExpressions.Regex.Match(p.Length > 0 ? p[0] : "", @"^[gG]([1-9][0-9]{0,2})\.([1-4])$");
                if (p.Length < 2 || (!slot.Success && !ushort.TryParse(p[0], System.Globalization.NumberStyles.HexNumber, null, out addr))
                    || (kind != "w" && kind != "b"))
                    throw new FormatException(path + " line " + lineNo + ": expected \"ADDR w|b name\" or \"gN.S w|b name\"");
                if (current < 0) { current = DefaultNumber; g.Numbers.Add(DefaultNumber); }
                var v = new Var();
                v.Group = (byte)current;
                v.Address = addr;
                if (slot.Success) v.Slot = slot.Groups[1].Value + "." + slot.Groups[2].Value;
                v.Word = kind == "w";
                v.Name = current.ToString("000") + "." + (g.VarsOf(v.Group).Count + 1) + " "
                    + (p.Length > 2 ? string.Join(" ", p, 2, p.Length - 2) : slot.Success ? p[0] : addr.ToString("X4"));
                v.Unit = unit;
                v.Factor = factor;
                v.Offset = offset;
                g.Vars.Add(v);
            }
            if (g.Vars.Count == 0) throw new FormatException(path + ": no variable");
            foreach (byte n in g.Numbers)
            {
                if (g.DataLength(n) == 0) throw new FormatException(path + ": group " + n + " has no variable");
                if (g.DataLength(n) > 40) throw new FormatException(path + ": group " + n + " has " + g.DataLength(n) + " bytes, the patch carries at most 40");
            }
            return g;
        }

        public List<MeasuredValue> Decode(byte group, byte[] d)
        {
            if (d.Length != DataLength(group))
                throw KLineException.Refusal("fast group " + group + ": " + d.Length + " data bytes instead of " + DataLength(group)
                    + " (the vars file does not match the flashed patch, or the ECU is not patched)");
            var list = new List<MeasuredValue>();
            int i = 0;
            foreach (Var v in VarsOf(group))
            {
                var m = new MeasuredValue();
                m.Known = true;
                m.Formula = 0xFF;
                m.Unit = v.Unit;
                m.Name = v.Name;
                int w = v.Word ? d[i] | (d[i + 1] << 8) : d[i];
                double raw = v.Word ? (short)w : w;
                m.Value = raw * v.Factor + v.Offset;
                i += v.Word ? 2 : 1;
                list.Add(m);
            }
            return list;
        }
    }

    /// <summary>KWP2000 (ISO 14230) after a 5-baud or fast init.</summary>
    public class Kwp2000Session : IKLineSession
    {
        const byte Tester = 0xF1;
        readonly KLineLink link;
        readonly byte ecu;
        double lastRx;

        public string Protocol { get { return "KWP2000"; } }

        /// <summary>Inter-request gap in ms (KWP2000 P3 min). 55 by default.</summary>
        public int P3 = 55;
        /// <summary>Gap in ms between request bytes (after each echo). -1 = whole frame at once.</summary>
        public int P4 = 5;

        public Kwp2000Session(KLineLink link, byte ecuAddress)
        {
            this.link = link;
            ecu = ecuAddress;
            // kw1281test waits 300 ms after the 5-baud handshake before the first request.
            lastRx = link.Now + 300;
        }

        /// <summary>Fast init then StartCommunication (0x81).</summary>
        public static Kwp2000Session FastInit(KLineLink link, byte ecuAddress)
        {
            link.FastInitLowHigh();
            var s = new Kwp2000Session(link, ecuAddress);
            s.Send(new byte[] { 0x81 });
            byte[] r = s.Receive();
            if (r[0] != 0xC1) throw new KLineException("StartCommunication answered " + KLineLink.Hex(r));
            return s;
        }

        void Send(byte[] data)
        {
            var f = new List<byte>();
            f.Add((byte)(0x80 | data.Length));
            f.Add(ecu);
            f.Add(Tester);
            f.AddRange(data);
            byte sum = 0;
            foreach (byte b in f) sum += b;
            f.Add(sum);
            if (P4 < 0) { link.WriteFrame(f.ToArray()); return; }
            // The EDC15 drops bytes sent back to back: one byte at a time, P4 ms apart (after the echo).
            for (int i = 0; i < f.Count; i++)
            {
                link.WriteByte(f[i]);
                if (P4 > 0 && i < f.Count - 1) link.SpinFor(P4);
            }
        }

        byte[] Receive()
        {
            var h = new List<byte>();
            byte fmt = link.ReadByte(1000);
            h.Add(fmt);
            int n = fmt & 0x3F;
            if ((fmt & 0xC0) != 0) { h.Add(link.ReadByte(100)); h.Add(link.ReadByte(100)); }
            if (n == 0) { n = link.ReadByte(100); h.Add((byte)n); }
            var body = new byte[n];
            for (int i = 0; i < n; i++) body[i] = link.ReadByte(100);
            byte ck = link.ReadByte(100);
            byte sum = 0;
            foreach (byte b in h) sum += b;
            foreach (byte b in body) sum += b;
            if (sum != ck) throw new KLineException("KWP2000 checksum " + ck.ToString("X2") + " instead of " + sum.ToString("X2"));
            lastRx = link.Now;
            return body;
        }

        public byte[] Request(params byte[] data)
        {
            if (data.Length >= 2 && data[0] == 0x10 && data[1] == 0x85)
                throw new KLineException("programming session (10 85) blocked: this code only reads");
            // P3: at least 55 ms between the end of an answer and the next request.
            double wait = lastRx + P3 + 1 - link.Now;
            if (wait > 0) KLineLink.Sleep((int)Math.Ceiling(wait));
            Send(data);
            while (true)
            {
                byte[] r = Receive();
                if (r.Length >= 3 && r[0] == 0x7F && r[2] == 0x78) continue;   // response pending
                if (r.Length >= 3 && r[0] == 0x7F)
                    throw new KLineException("ECU refused service " + r[1].ToString("X2") + ", code " + r[2].ToString("X2"));
                if (r.Length == 0 || r[0] != (byte)(data[0] | 0x40))
                    throw new KLineException("unexpected answer " + KLineLink.Hex(r));
                return r;
            }
        }

        /// <summary>
        /// Opens the VAG diagnostic session (10 89), falling back on the standard default
        /// session (10 81). Measuring blocks are refused (7F 21 11) before it. Never 10 85:
        /// that is the programming session used for flashing.
        /// </summary>
        public byte StartDiagnosticSession()
        {
            KLineException last = null;
            foreach (byte sub in new byte[] { 0x89, 0x81 })
            {
                try { Request(0x10, sub); return sub; }
                catch (KLineException e) { last = e; }
            }
            throw last;
        }

        public List<string> Identify()
        {
            var lines = new List<string>();
            var enc = Encoding.GetEncoding(1252);
            foreach (byte id in new byte[] { 0x9B, 0x9A, 0x91 })
            {
                try
                {
                    byte[] r = Request(0x1A, id);
                    var txt = new StringBuilder();
                    for (int i = 2; i < r.Length; i++) txt.Append(r[i] >= 0x20 && r[i] < 0x7F ? (char)r[i] : '.');
                    lines.Add("1A " + id.ToString("X2") + ": " + txt.ToString().Trim('.', ' ') + "   [" + KLineLink.Hex(r) + "]");
                }
                catch (KLineException e) { lines.Add("1A " + id.ToString("X2") + ": " + e.Message); }
            }
            return lines;
        }

        public List<MeasuredValue> ReadGroup(byte group)
        {
            byte[] r = Request(0x21, group);             // readDataByLocalIdentifier = measuring block
            // 61 <group> then 3-byte cells, padded to 8 cells with formula 25 (unused).
            List<MeasuredValue> v = MeasuredValue.FromTriplets(r, 2);
            while (v.Count > 0 && v[v.Count - 1].Formula == 0x25) v.RemoveAt(v.Count - 1);
            return v;
        }

        public void KeepAlive() { Request(0x3E, 0x01); }

        public void Dispose()
        {
            try { Request(0x82); } catch { }             // StopCommunication
        }
    }

    public static class KLineConnect
    {
        /// <summary>Wakes the ECU and opens the session matching the keyword it sends back.</summary>
        /// <param name="kwp">
        /// EDC15 switch to KWP2000, as kw1281test does it before a flash read: wake up in KW1281
        /// at 9600, end that session, wait 1 s, wake up again at 10400: the ECU then answers KWP2000.
        /// </param>
        public static IKLineSession Open(KLineLink link, byte ecuAddress, bool fastInit, bool kwp)
        {
            if (fastInit) return Kwp2000Session.FastInit(link, ecuAddress);
            if (kwp)
            {
                link.Baud = 9600;
                int first = link.SlowInit(ecuAddress, false);
                if (first == 1281)
                {
                    new Kw1281Session(link).Dispose();     // reads the ident, then EndOutput
                    KLineLink.Sleep(1000);
                }
                else if (first >= 2000) return new Kwp2000Session(link, ecuAddress);
                link.Baud = 10400;
                int second = link.SlowInit(ecuAddress, false);
                if (second < 2000) throw new KLineException("second wake-up answered KW" + second + ", not KWP2000");
                var s = new Kwp2000Session(link, ecuAddress);
                try { s.StartDiagnosticSession(); }
                catch { s.Dispose(); throw; }           // StopCommunication, back to normal
                return s;
            }
            int kw = link.SlowInit(ecuAddress, false);
            if (kw == 1281) return new Kw1281Session(link);
            if (kw >= 2000 && kw <= 2031) return new Kwp2000Session(link, ecuAddress);
            throw new KLineException("unknown keyword KW" + kw);
        }
    }
}

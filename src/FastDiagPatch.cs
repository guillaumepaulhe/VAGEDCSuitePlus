using System;
using System.Collections.Generic;
using System.Text;
using VAGSuite.KLine;

namespace VAGSuite
{
    /// <summary>
    /// "Fast diag" patch for the EDC15P 038906019EP, SW 1037362631 (A4 1.9 TDI, SG 1442), from rea-edc15p
    /// (tools/make_fastdiag_patch.py + make_kwtiming_patch.py, tested on the bench 2026-12-03):
    ///   1. KW1281 group 96 (the vars file) answers one E7 block of up to 40 raw RAM bytes:
    ///      hook at file 0x296A2 (CMPB RL6,#0x7D -> JMPS 0x0C,0x9D40), code at file 0x49D40 in the 0xC3 filler.
    ///   1b. Option C: their answer blocks are streamed without waiting for the tester's complements
    ///      (hook at file 0x3141E, code at 0x4BF00). The live logger detects it. Option 2: up to 2 bytes
    ///      per 2 ms tick through the ASC0 transmit buffer (1 byte per tick if S0TBIR never sets).
    ///      Option 3 (continuous, optional): after a fast-group answer the ECU takes the same request again
    ///      by itself, 31 answers out of 32; needs this suite's live logger (Kw1281Session).
    ///   2. KW1281 byte pacing (calibration, 3 codeblocks): wait before each byte 8 -> 0 (file 0x530B6...),
    ///      wait before the ECU's answer block 24 -> 2 (file 0x530BA...). 3.4 -> 8.2 groups/s on the bench.
    /// Every patch point is checked against the original bytes first; any other software is refused.
    /// Offsets and RAM here are the EP ones; on the 038906019LA family Edc15pFamily.LA translates them: same KW1281 driver
    /// with its RAM shifted by 0x0A (hooks 0x2A812 / 0x31C22, TX buffer CF9A, timing table [CB+0x140A] = 0x31EE), group
    /// routine at 0x4AA00, and the vars file (EP addresses) mapped variable by variable (Edc15pFamily.LA.R).
    /// Checksums are not touched here: the caller corrects them.
    /// </summary>
    public static class FastDiagPatch
    {
        public const int Base = 0x080000;
        // EP offsets; Edc15pFamily.Platform translates them (P.C / P.R) for the other families.
        public const int HookOffset = 0x296A2;
        public const int CodeOffset = 0x49D40;            // EP; Platform.GroupCode / StreamCode / FreeEnd per program
        static readonly byte[] HookOriginal = { 0x47, 0xFC, 0x7D, 0x00 };   // CMPB RL6,#0x7D
        // KW1281 timing table of each codeblock: [CB+0x13EA] (EP; P.R(0x13EA) = 0x140A in the LA), 0x30B0 in the EP.
        const int ByteWait = 6, BlockWait = 10;            // table offsets: +6 = 8 ms, +0x0A = 24 ms
        public const int NewByteWait = 0, NewBlockWait = 2;
        // Option C (rea-edc15p make_optionc_patch.py, bench 2026-12-03: group 96 7.5 -> 12.5 reads/s): the
        // answer block of a fast group goes out one byte per 2 ms tick without waiting for the tester's
        // complements. Hook on the TX state 5 entry (MOV R2,0x13EA) of the KW1281 driver.
        public const int StreamHookOffset = 0x3141E;     // phys 0x0B141E
        static byte[] StreamHookOriginal(Edc15pFamily.Platform P) { return Op(0xF2, 0xF2, P.R(0x13EA)); }   // MOV R2,0x13EA
        const byte StreamWait = 32;                      // option 2: S0TBIR polls before giving up the 2nd byte

        public class Change
        {
            public string Name;
            public int Offset;
            public byte[] Before, After;
        }

        /// <summary>
        /// The changes for this file, or throws ArgumentException with the reason (other software,
        /// already patched, bad vars file). An already applied timing change is skipped, not an error.
        /// vars = null: KW1281 timing only (6 calibration bytes, no code added).
        /// </summary>
        public static List<Change> Plan(byte[] file, FastGroup vars) { return Plan(file, vars, false); }

        /// <summary>continuous = option 3 (fast-group answers repeat without requests, see AssembleStream).</summary>
        public static List<Change> Plan(byte[] file, FastGroup vars, bool continuous)
        {
            Edc15pFamily.Platform P = Edc15pFamily.Of(file);
            if (vars != null && vars.Vars.Count == 0) throw new ArgumentException("no variable to stream");

            var changes = new List<Change>();
            if (vars != null)
            {
                int hook = P.C(HookOffset), codeOffset = P.GroupCode, streamHook = P.C(StreamHookOffset), streamCode = P.StreamCode;
                byte[] hookNew = JmpsTo(codeOffset);
                if (Same(file, hook, hookNew))
                    throw new ArgumentException("the fast diag hook is already in this file");
                if (!Same(file, hook, HookOriginal))
                    throw new ArgumentException("unexpected bytes at the hook 0x" + hook.ToString("X5") + ": not the original software");
                byte[] code = Assemble(vars, P);
                if (codeOffset + code.Length > P.FreeEnd) throw new ArgumentException("routine too long");
                for (int i = 0; i < code.Length; i++)
                    if (file[codeOffset + i] != 0xC3) throw new ArgumentException("the routine area 0x" + codeOffset.ToString("X5") + " is not free (0xC3) filler");
                changes.Add(Make(file, "fast diag hook (groups " + GroupList(vars) + ")", hook, hookNew));
                changes.Add(Make(file, "fast diag routine (" + vars.Vars.Count + " variables)", codeOffset, code));

                byte[] stream = AssembleStream(vars, continuous, P);
                if (!Same(file, streamHook, StreamHookOriginal(P)))
                    throw new ArgumentException("unexpected bytes at the KW1281 TX state 5 0x" + streamHook.ToString("X5") + ": not the original software");
                if (codeOffset + code.Length > streamCode) throw new ArgumentException("fast diag routine overlaps the stream hook");
                for (int i = 0; i < stream.Length; i++)
                    if (file[streamCode + i] != 0xC3) throw new ArgumentException("the stream hook area 0x" + streamCode.ToString("X5") + " is not free (0xC3) filler");
                changes.Add(Make(file, "fast group streaming hook (KW1281 TX state 5)", streamHook, JmpsTo(streamCode)));
                changes.Add(Make(file, "fast group streaming routine (no complement wait for groups " + GroupList(vars) + ")"
                    + (continuous ? ", continuous" : ""), streamCode, stream));
                if (streamCode + stream.Length > P.FreeEnd) throw new ArgumentException("stream routine too long");
            }

            int cb = 1;
            foreach (int t in TableOffsets(file, P))
            {
                if (t < 0) { cb++; continue; }
                AddWord(file, changes, "KW1281 wait before each byte, codeblock " + cb, t + ByteWait, 8, NewByteWait);
                AddWord(file, changes, "KW1281 wait before the answer block, codeblock " + cb, t + BlockWait, 24, NewBlockWait);
                cb++;
            }
            if (changes.Count == 0) throw new ArgumentException("nothing to change: the KW1281 timing is already patched");
            return changes;
        }

        /// <summary>The KW1281 timing table of each codeblock window P.Windows ([CB + P.R(0x13EA)], a DPP0/DPP1 address: 0x30B0 in
        /// the EP, 0x31EE in the LA, 0x6B28 in the CJ), -1 for an unused (0xC3) window; ArgumentException when a table does not
        /// start with 200, 18.</summary>
        static int[] TableOffsets(byte[] file, Edc15pFamily.Platform P)
        {
            int[] r = new int[P.Windows.Length];
            for (int i = 0; i < r.Length; i++)
            {
                int w = P.Windows[i];
                int ptr = Word(file, w + P.R(0x13EA));
                if (ptr == 0xC3C3 && Filler(file, w, 0x100)) { r[i] = -1; continue; }
                int t = w + ptr;
                if (ptr >= 0x8000 || Word(file, t) != 200 || Word(file, t + 2) != 18)
                    throw new ArgumentException("KW1281 timing table not found at 0x" + t.ToString("X5"));
                r[i] = t;
            }
            return r;
        }

        /// <summary>The 4 MOV S0BG,#imm of the KW1281 driver (EP file 0x3009E...): 0x33 = 9600 stock, 0x0C = the
        /// dropped "option B" 38400 test patch.</summary>
        static readonly int[] KwBaudOffsets = { 0x3009E, 0x301B6, 0x30ED2, 0x314E4 };

        /// <summary>
        /// The changes that put back the original bytes of every fast diag patch point found in this file
        /// (routines and hooks, option C, KW1281 timing, and the dropped 38400 test): on a patched copy of
        /// the original software the result equals the original, checksums apart (the caller corrects them).
        /// Throws ArgumentException for other software, a hook that is not ours, or nothing to remove.
        /// </summary>
        public static List<Change> RemovalPlan(byte[] file)
        {
            Edc15pFamily.Platform P = Edc15pFamily.Of(file);
            int codeOffset = P.GroupCode;

            var changes = new List<Change>();
            RestoreHook(file, changes, "fast diag hook", P.C(HookOffset), HookOriginal, codeOffset);
            RestoreHook(file, changes, "fast group streaming hook (KW1281 TX state 5)", P.C(StreamHookOffset), StreamHookOriginal(P), P.StreamCode);

            // Both routines live in the 0xC3 filler [GroupCode, FreeEnd) of the original (checked on the ORI).
            int first = -1, last = -1;
            for (int i = codeOffset; i < P.FreeEnd; i++)
                if (file[i] != 0xC3) { if (first < 0) first = i; last = i; }
            if (first >= 0)
            {
                byte[] fill = new byte[last - first + 1];
                for (int i = 0; i < fill.Length; i++) fill[i] = 0xC3;
                changes.Add(Make(file, "fast diag routines removed (0xC3 filler back)", first, fill));
            }

            int cb = 1;
            foreach (int t in TableOffsets(file, P))
            {
                if (t < 0) { cb++; continue; }
                RestoreWord(file, changes, "KW1281 wait before each byte, codeblock " + cb, t + ByteWait, 8);
                RestoreWord(file, changes, "KW1281 wait before the answer block, codeblock " + cb, t + BlockWait, 24);
                cb++;
            }

            foreach (int ep in KwBaudOffsets)
            {
                int o = P.C(ep);
                if (file[o - 2] != 0xE6 || file[o - 1] != 0x5A || file[o + 1] != 0x00)
                    throw new ArgumentException("unexpected bytes at the KW1281 baud setting 0x" + o.ToString("X5"));
                if (file[o] == 0x0C) changes.Add(Make(file, "KW1281 baud 38400 -> 9600 (S0BG 0x0C -> 0x33)", o, new byte[] { 0x33 }));
                else if (file[o] != 0x33) throw new ArgumentException("unexpected KW1281 baud setting 0x" + file[o].ToString("X2") + " at 0x" + o.ToString("X5"));
            }

            if (changes.Count == 0) throw new ArgumentException("no fast diag patch in this file: it is already original at every patch point");
            return changes;
        }

        static void RestoreHook(byte[] file, List<Change> changes, string name, int offset, byte[] original, int codeOffset)
        {
            if (Same(file, offset, original)) return;
            if (!Same(file, offset, JmpsTo(codeOffset)))
                throw new ArgumentException("unexpected bytes at the " + name + " 0x" + offset.ToString("X5") + ": not the fast diag patch");
            changes.Add(Make(file, name + " removed (original instruction back)", offset, (byte[])original.Clone()));
        }

        static void RestoreWord(byte[] file, List<Change> changes, string name, int offset, int stock)
        {
            int now = Word(file, offset);
            if (now == stock) return;
            if (now > stock) throw new ArgumentException(name + ": " + now + " at 0x" + offset.ToString("X5") + ", expected at most " + stock);
            changes.Add(Make(file, name + " " + now + " -> " + stock + " ms", offset, new byte[] { (byte)stock, (byte)(stock >> 8) }));
        }

        static void AddWord(byte[] file, List<Change> changes, string name, int offset, int stock, int value)
        {
            int now = Word(file, offset);
            if (now == value) return;                      // already done
            if (now != stock) throw new ArgumentException(name + ": " + now + " at 0x" + offset.ToString("X5") + ", expected " + stock);
            changes.Add(Make(file, name + " " + stock + " -> " + value + " ms", offset, new byte[] { (byte)value, (byte)(value >> 8) }));
        }

        /// <summary>
        /// The C166 routine (same bytes as rea-edc15p make_fastdiag_patch.py): a dispatch that compares RL6 with
        /// each custom group (CMPB + JMPR cc_Z), the displaced CMPB RL6,#0x7D and the jump back, then one
        /// stream block per group (copy its RAM variables to the TX buffer, set length and title E7).
        /// </summary>
        public static byte[] Assemble(FastGroup vars) { return Assemble(vars, Edc15pFamily.EP); }

        /// <summary>The routine for the program of platform P: the vars file holds 038906019EP addresses, P.R translates them.</summary>
        public static byte[] Assemble(FastGroup vars, Edc15pFamily.Platform P)
        {
            var groups = vars.Numbers;
            int[] starts = new int[groups.Count];
            List<byte> c = null;
            for (int pass = 0; pass < 2; pass++)
            {
                c = new List<byte>();
                for (int i = 0; i < groups.Count; i++)
                {
                    c.AddRange(new byte[] { 0x47, 0xFC, groups[i], 0x00 });         // CMPB RL6,#group
                    int rel = (starts[i] - (c.Count + 2)) / 2;
                    if (pass == 1 && (rel < -128 || rel > 127)) throw new ArgumentException("routine too long (JMPR range)");
                    c.AddRange(new byte[] { 0x2D, (byte)rel });                     // JMPR cc_Z,stream
                }
                c.AddRange(HookOriginal);                                           // CMPB RL6,#0x7D (displaced)
                c.AddRange(JmpsTo(P.C(0x296A6)));                                   // back to the original flow
                for (int i = 0; i < groups.Count; i++)
                {
                    starts[i] = c.Count;
                    c.AddRange(Op(0xF2, 0xF5, P.R(0xCF5E)));              // stream: MOV R5,0xCF5E (TX buffer)
                    int off = 3;
                    foreach (FastGroup.Var v in vars.VarsOf(groups[i]))
                    {
                        int va = v.Slot != null ? P.SlotRam(v.Slot) : P.R(v.Address);
                        if (va < 0xC000 || va > 0xFDFF) throw new ArgumentException("0x" + va.ToString("X4") + " is outside RAM 0xC000-0xFDFF");
                        if (v.Word)
                        {
                            if ((va & 1) != 0) throw new ArgumentException("word 0x" + va.ToString("X4") + " is odd (C166 trap)");
                            c.AddRange(new byte[] { 0xF2, 0xF4, (byte)va, (byte)(va >> 8) });   // MOV R4,addr
                            c.AddRange(new byte[] { 0xE4, 0x85, (byte)off, 0x00 });                           // MOVB [R5+#off],RL4
                            c.AddRange(new byte[] { 0xE4, 0x95, (byte)(off + 1), 0x00 });                     // MOVB [R5+#off+1],RH4
                            off += 2;
                        }
                        else
                        {
                            c.AddRange(new byte[] { 0xF3, 0xF8, (byte)va, (byte)(va >> 8) });   // MOVB RL4,addr
                            c.AddRange(new byte[] { 0xE4, 0x85, (byte)off, 0x00 });
                            off += 1;
                        }
                    }
                    if (off - 3 > 40) throw new ArgumentException("group " + groups[i] + ": " + (off - 3) + " data bytes, at most 40");
                    c.AddRange(new byte[] { 0xE7, 0xF8, (byte)off, 0x00 });        // MOVB RL4,#len
                    c.AddRange(new byte[] { 0xB9, 0x85 });                          // MOVB [R5],RL4
                    c.AddRange(new byte[] { 0xE7, 0xF8, 0xE7, 0x00 });              // MOVB RL4,#0xE7 (title)
                    c.AddRange(new byte[] { 0xE4, 0x85, 0x02, 0x00 });              // MOVB [R5+#2],RL4
                    c.AddRange(JmpsTo(P.C(0x296F4)));                               // original epilogue
                }
            }
            if (c.Count % 2 != 0) throw new InvalidOperationException("odd routine length");
            return c.ToArray();
        }

        /// <summary>
        /// Option C routine with option 2 (same bytes as make_optionc_patch.py --stream2): when the request
        /// being answered is a group read (title 0x29, [[0xCF62]-1]) of a fast group ([[0xCF62]]), run the TX
        /// state 3 code (0x0B13D6-0x0B1408: next byte, no complement wait) inline, then send a 2nd byte in
        /// the same tick if S0TBIR (S0TBIC.7, ESFR 0xF19C under EXTR) shows S0TBUF free within a bounded wait.
        /// The last 2 bytes before the ETX and the ETX go out alone. Otherwise replay MOV R2,0x13EA and go
        /// back to 0x0B1422. Emulated in rea-edc15p tools/test_optionc2.py.
        /// </summary>
        public static byte[] AssembleStream(FastGroup vars) { return AssembleStream(vars, false); }

        /// <summary>
        /// continuous (option 3, same bytes as make_optionc_patch.py --continuous): at the end of a fast-group
        /// answer, unless (answer counter &amp; 0x3E) == 0, write the request "04 cnt+1 29 group 03" into the RX
        /// buffer 0xE3FE and set the KW1281 driver as after a completed reception (0x0B12D0-0x0B130C):
        /// the application answers again with no tester byte. Every 32nd answer ends normally.
        /// Emulated in rea-edc15p tools/test_optionc3.py (same RAM as a real reception).
        /// </summary>
        public static byte[] AssembleStream(FastGroup vars, bool continuous) { return AssembleStream(vars, continuous, Edc15pFamily.EP); }

        public static byte[] AssembleStream(FastGroup vars, bool continuous, Edc15pFamily.Platform P)
        {
            byte[] hookOriginal = StreamHookOriginal(P);
            var c = new List<byte>();
            c.AddRange(Op(0xF2, 0xF0, P.R(0xCF62)));                 // MOV R0,0xCF62
            c.AddRange(new byte[] { 0xF4, 0x20, 0xFF, 0xFF });                 // MOVB RL1,[R0+#-1] (title)
            c.AddRange(new byte[] { 0x47, 0xF2, 0x29, 0x00 });                 // CMPB RL1,#0x29
            int jnz = c.Count; c.AddRange(new byte[] { 0x3D, 0x00 });          // JMPR cc_NZ,normal
            c.AddRange(new byte[] { 0xA9, 0x20 });                             // MOVB RL1,[R0] (group)
            var jz = new List<int>();
            foreach (byte g in vars.Numbers)
            {
                c.AddRange(new byte[] { 0x47, 0xF2, g, 0x00 });                // CMPB RL1,#group
                jz.Add(c.Count); c.AddRange(new byte[] { 0x2D, 0x00 });        // JMPR cc_Z,fast
            }
            int normal = c.Count;
            c.AddRange(hookOriginal);                                          // MOV R2,0x13EA (displaced)
            c.AddRange(JmpsTo(P.C(0x31422)));                                  // back to the state 5 code
            int fast = c.Count;
            c.AddRange(hookOriginal);                                          // fast: MOV R2,0x13EA (= 0x0B13D6)
            c.AddRange(new byte[] { 0xD4, 0x12, 0x06, 0x00 });                 // MOV R1,[R2+#6] (byte wait)
            c.AddRange(Op(0x42, 0xF1, P.R(0xE3FA)));                 // CMP R1,0xE3FA
            int jExit = c.Count; c.AddRange(new byte[] { 0xED, 0x00 });        // JMPR cc_UGT,exit
            c.AddRange(new byte[] { 0xE0, 0x10 });                             // MOV R0,#1
            c.AddRange(Op(0x04, 0xF0, P.R(0xE564)));                 // ADD 0xE564,R0 (next byte)
            c.AddRange(Op(0xF6, 0x8E, P.R(0xE3FA)));                 // MOV 0xE3FA,ZEROS
            c.AddRange(new byte[] { 0xE1, 0x50 });                             // MOVB RL0,#5
            c.AddRange(Op(0xF7, 0xF0, P.R(0xE569)));                 // MOVB 0xE569,RL0 (state 5)
            c.AddRange(P.BitOp(0x0E, 0xFD50, 3));                                                // BCLR FD50.3
            c.AddRange(Op(0xF2, 0xF1, P.R(0xE564)));                 // MOV R1,0xE564
            c.AddRange(new byte[] { 0xD1, 0x80, 0x7E, 0xCE });                 // EXTR #1; BCLR S0TBIC.7
            c.AddRange(new byte[] { 0xB4, 0x01, 0xB0, 0xFE });                 // MOVB S0TBUF,[R1] (byte 1)
            c.AddRange(Op(0xF2, 0xF0, P.R(0xC296)));                 // MOV R0,0xC296 (ETX address)
            c.AddRange(Op(0xF6, 0xF0, P.R(0xC4F0)));                 // MOV 0xC4F0,R0
            c.AddRange(new byte[] { 0x40, 0x10 });                             // CMP R1,R0
            int jEnd = c.Count; c.AddRange(new byte[] { 0x9D, 0x00 });         // JMPR cc_NC,end (ETX sent)
            c.AddRange(new byte[] { 0x08, 0x12 });                             // ADD R1,#2
            c.AddRange(new byte[] { 0x40, 0x10 });                             // CMP R1,R0
            int jLast = c.Count; c.AddRange(new byte[] { 0x9D, 0x00 });        // JMPR cc_NC,restore (last 2 alone)
            c.AddRange(new byte[] { 0xE6, 0xF2, StreamWait, 0x00 });           // MOV R2,#StreamWait
            int w = c.Count;
            c.AddRange(new byte[] { 0xD1, 0x80 });                             // w: EXTR #1
            int jb = c.Count; c.AddRange(new byte[] { 0x8A, 0xCE, 0x00, 0x70 }); // JB S0TBIC.7,send2
            c.AddRange(new byte[] { 0xA0, 0x02 });                             // CMPD1 R2,#0
            int jLoop = c.Count; c.AddRange(new byte[] { 0x3D, 0x00 });        // JMPR cc_NZ,w
            int jTimeout = c.Count; c.AddRange(new byte[] { 0x0D, 0x00 });     // JMPR cc_UC,restore (1 byte)
            int send2 = c.Count;
            c.AddRange(new byte[] { 0xE0, 0x10 });                             // send2: MOV R0,#1
            c.AddRange(Op(0x04, 0xF0, P.R(0xE564)));                 // ADD 0xE564,R0
            c.AddRange(Op(0xF2, 0xF1, P.R(0xE564)));                 // MOV R1,0xE564
            c.AddRange(new byte[] { 0xD1, 0x80, 0x7E, 0xCE });                 // EXTR #1; BCLR S0TBIC.7
            c.AddRange(new byte[] { 0xB4, 0x01, 0xB0, 0xFE });                 // MOVB S0TBUF,[R1] (byte 2)
            int restore = c.Count;
            c.AddRange(Op(0xF2, 0xF1, P.R(0xE564)));                 // restore: MOV R1,0xE564
            c.AddRange(Op(0xF2, 0xF0, P.R(0xC296)));                 // MOV R0,0xC296
            c.AddRange(hookOriginal);                                          // MOV R2,0x13EA (as state 3 leaves them)
            int exit = c.Count;
            c.AddRange(JmpsTo(P.C(0x3149C)));                                  // exit: common TX exit
            int end = c.Count, endNormal = -1, jStop = -1, jSynth = -1;
            if (continuous)
            {
                c.AddRange(Op(0xF3, 0xF0, P.R(0xE4AC)));             // end: MOVB RL0,0xE4AC (answer counter)
                c.AddRange(new byte[] { 0x67, 0xF0, 0x3E, 0x00 });             // ANDB RL0,#0x3E
                jStop = c.Count; c.AddRange(new byte[] { 0x2D, 0x00 });        // JMPR cc_Z,endNormal (1 in 32)
                c.AddRange(Op(0xF3, 0xF0, P.R(0xE4AC)));             // MOVB RL0,0xE4AC
                c.AddRange(new byte[] { 0x09, 0x01 });                         // ADDB RL0,#1
                c.AddRange(Op(0xF7, 0xF0, P.R(0xE3FF)));             // MOVB 0xE3FF,RL0 (request counter)
                c.AddRange(new byte[] { 0xE1, 0x40 });                         // MOVB RL0,#4
                c.AddRange(Op(0xF7, 0xF0, P.R(0xE3FE)));             // MOVB 0xE3FE,RL0 (request length)
                c.AddRange(new byte[] { 0xE1, 0x30 });                         // MOVB RL0,#3
                c.AddRange(Op(0xF7, 0xF0, P.R(0xE402)));             // MOVB 0xE402,RL0 (request ETX)
                c.AddRange(Op(0xF7, 0xF0, P.R(0xE558)));             // MOVB 0xE558,RL0 (last byte received)
                c.AddRange(Op(0xF7, 0xF0, P.R(0xF97D)));             // MOVB 0xF97D,RL0 (3 = block received)
                c.AddRange(Op(0xE6, 0xF0, P.R(0xE402)));             // MOV R0,#0xE402
                c.AddRange(Op(0xF6, 0xF0, P.R(0xE562)));             // MOV 0xE562,R0
                c.AddRange(Op(0xF6, 0xF0, P.R(0xF978)));             // MOV 0xF978,R0
                c.AddRange(Op(0xF6, 0xF0, P.R(0xF956)));             // MOV 0xF956,R0
                c.AddRange(Op(0xF7, 0x8E, P.R(0xE57E)));             // MOVB 0xE57E,ZEROS
                c.AddRange(Op(0xF7, 0x8E, P.R(0xE57F)));             // MOVB 0xE57F,ZEROS
                c.AddRange(Op(0xF6, 0x8E, P.R(0xE3FA)));             // MOV 0xE3FA,ZEROS
                c.AddRange(new byte[] { 0xE1, 0x20 });                         // MOVB RL0,#2
                c.AddRange(Op(0xF7, 0xF0, P.R(0xE56B)));             // MOVB 0xE56B,RL0 (receive mode)
                c.AddRange(new byte[] { 0xE1, 0x10 });                         // MOVB RL0,#1
                c.AddRange(Op(0xF7, 0xF0, P.R(0xE568)));             // MOVB 0xE568,RL0 (block complete)
                c.AddRange(P.BitOp(0x0F, 0xFD50, 3));                                            // BSET FD50.3
                jSynth = c.Count; c.AddRange(new byte[] { 0x0D, 0x00 });       // JMPR cc_UC,restore
                endNormal = c.Count;
            }
            c.AddRange(JmpsTo(P.C(0x3140A)));                                  // end of block (state 3)
            c[jnz + 1] = Rel(jnz, normal);
            foreach (int j in jz) c[j + 1] = Rel(j, fast);
            c[jExit + 1] = Rel(jExit, exit);
            c[jEnd + 1] = Rel(jEnd, end);
            c[jLast + 1] = Rel(jLast, restore);
            c[jb + 2] = Rel(jb + 2, send2);                                    // JB: 4 bytes, rel from its end
            c[jLoop + 1] = Rel(jLoop, w);
            c[jTimeout + 1] = Rel(jTimeout, restore);
            if (continuous)
            {
                c[jStop + 1] = Rel(jStop, endNormal);
                c[jSynth + 1] = Rel(jSynth, restore);
            }
            return c.ToArray();
        }

        /// <summary>Whether every variable of vars has a RAM address in the program of platform P (and the routine assembles).</summary>
        public static bool Fits(FastGroup vars, Edc15pFamily.Platform P)
        {
            try { Assemble(vars, P); return true; }
            catch (ArgumentException) { return false; }
        }

        static byte Rel(int at, int target)
        {
            int r = (target - (at + 2)) / 2;
            if (r < -128 || r > 127) throw new ArgumentException("stream routine too long (JMPR range)");
            return (byte)r;
        }

        public static void ApplyTo(byte[] file, IEnumerable<Change> changes)
        {
            foreach (Change ch in changes) Array.Copy(ch.After, 0, file, ch.Offset, ch.After.Length);
        }

        /// <summary>Bytes as Tools.savedatatobinary takes them for EDC15 files: each word high byte first.</summary>
        public static byte[] SuiteBytes(byte[] fileOrder)
        {
            byte[] b = new byte[fileOrder.Length];
            for (int i = 0; i + 1 < b.Length; i += 2) { b[i] = fileOrder[i + 1]; b[i + 1] = fileOrder[i]; }
            return b;
        }

        public static string GroupList(FastGroup vars)
        {
            var n = new List<string>();
            foreach (byte g in vars.Numbers) n.Add(g.ToString());
            return string.Join(", ", n.ToArray());
        }

        static Change Make(byte[] file, string name, int offset, byte[] after)
        {
            Change ch = new Change();
            ch.Name = name;
            ch.Offset = offset;
            ch.After = after;
            ch.Before = new byte[after.Length];
            Array.Copy(file, offset, ch.Before, 0, after.Length);
            return ch;
        }

        static byte[] Jmps(int seg, int off) { return new byte[] { 0xFA, (byte)seg, (byte)off, (byte)(off >> 8) }; }

        /// <summary>JMPS to the code at this file offset.</summary>
        static byte[] JmpsTo(int fileOffset) { int a = fileOffset + Base; return Jmps(a >> 16, a & 0xFFFF); }

        /// <summary>4-byte instruction op reg word (word little-endian).</summary>
        static byte[] Op(int op, int reg, int word) { return new byte[] { (byte)op, (byte)reg, (byte)word, (byte)(word >> 8) }; }

        static int Word(byte[] f, int o) { return f[o] | (f[o + 1] << 8); }

        static bool Filler(byte[] f, int o, int n)
        {
            for (int i = 0; i < n; i++) if (f[o + i] != 0xC3) return false;
            return true;
        }

        static bool Same(byte[] f, int o, byte[] b)
        {
            for (int i = 0; i < b.Length; i++) if (f[o + i] != b[i]) return false;
            return true;
        }
    }
}

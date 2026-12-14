# VAGEDCSuite+

An improved version of **VAGEDCSuite** for **Bosch EDC15P** ECUs (VAG 1.9 / 2.0 TDI). Same map
editor, plus live K-line logging, ECU flashing and extra tuning tools — see
[Added over stock VAGEDCSuite](#added-over-stock-vagedcsuite).

📥 **[Download the latest release](https://github.com/guillaumepaulhe/VAGEDCSuitePlus/releases/latest)**:
`VAGEDCSuitePlus-Setup-*.exe` installs it for your Windows user (no administrator rights needed) and
keeps it up to date: at startup (once a day, can be turned off in Settings) or with **Check for
updates**, it offers new releases and installs them in one click. The `.zip` is a portable copy.
It needs the .NET Framework 3.5 (the installer offers to enable it).

![VAGEDCSuite+ — map editor and live group-96 dashboard](docs/screenshot.png)

You need a **KKL cable with an FTDI chip** (plugged into the OBD port) for live logging and
ECU read / write.

> ⚠️ **Flashing an ECU can brick it.** Always keep the original unmodified `.bin`, test a patch on a
> **bench ECU** first, and have a recovery path (boot mode / MPPS). Use at your own risk.

## Compatible firmware

The fast diag patch checks the software number and the KW1281 driver code before patching; the popup
tells you whether the open file is compatible. Supported program families (≈ 205 software versions):

| Family | Versions | Part numbers (examples) | Car-tested |
|---|---|---|---|
| **038906019EP** | 45 | EP, HJ, HK, HH, AT, FE, FG, FP, GQ, ER, FN, CF, FK, GL, GS, FT, JL, DQ, DL, DE, DD, MQ, JQ, JP, FH, GG, CK, LP … | ✅ EP, HJ |
| **038906019LA** | 36 | LA, KG, KJ, LC, LJ, LM, MS, NA–NT, PA, PB, 045906019B*, CA | not yet |
| **038906019KE** | 7 | KE, KH, KB, KP, BH, LA (SW 1037366587) | not yet |
| **038906019HQ** | 7 | HQ, HR, HT, AG, FS, JM (1.9 TDI) | not yet |
| **038906019EA** | 7 | EA, EB, DF, BM, EK, EM, FJ (1.9 TDI) | not yet |
| **038906019DS** | 9 | DS, DT, CK, BS, EH, BN | not yet |
| **038906019FC** | 6 | FC, EF, CG, LQ | not yet |
| **038906019AF** | 2 | AF | not yet |
| **038906019CJ** | 17 | CJ, AJ, AQ, AR, BK, CC, CD, CL, AB, J, ET (older programs, codeblocks at 0x58000) | ✅ AJ (bench) |
| **038906019AR** | 1 | AR (SW 1037352270) | not yet |

| **EDC15VM+** (VE pump) | 68 | 038906012 (1.9 TDI / SDI: A, AB, AH, AJ, AT, B, BB, BL, BM, BN, C, CA, CT, F, FA, FB, FK, H, HA, HF, JJ, K, L, M, Q, S, T…), 074906018 (T4 2.5 TDI: AH, AJ, AK, AL, BG, BK, M, N…) | not yet |

The EDC15VM+ programs read other values in blocks 1.3, 4.2 and 4.4 than the PD ones: their fast group comes from
`fastdiag_vars_vm.txt` (the patch picks it). The Audi V6 2.5 TDI (EDC15VM+, 4B / 8E / 4Z7907401) and the other
1.2 / 1.4 TDI programs (045906019 A*, D, K, S, T, L, M…) are not supported.

Other software is refused with a message. The exact SW-number list is in `Edc15pFamily.cs`.

## Added over stock VAGEDCSuite

On top of [Blackfrosch/VAGEDCSuite](https://github.com/Blackfrosch/VAGEDCSuite), this build adds:

**Tuning-ribbon map shortcuts** — maps stock does not name or expose:

- **SVRL** — the *rev limiter* (maximum engine speed): where the ECU pulls fuel to cap RPM.
- **PID** — the *boost-controller* gains: P / I / D amplification and the DT1 memory factor (the N75
  closed loop).
- **BIP** — the three injector *begin-of-injection* maps: SOI correction, basic line, and temperature
  correction (needle-lift / BIP sensor).
- **Switches** — one button per switch map of the tuning codeblock (MAP/MAF switch, left-foot-brake
  switch, …), filled when a file is opened.

**Tools:**

- **Fast diag patch** / **Remove fast diag patch** — the custom KW1281 fast group 96 and the shorter
  K-line byte timing, for real-time logging.
- **Log viewer / live** — VCDS CSV logs and live KW1281 reading through the KKL cable: graph, CSV
  record, live dashboard, and map trace onto the editor.
- **ECU read / write** — K-line flash read and write through the bundled `kw1281`.
- **End of injection** and **Extrapolate durations** calculators.
- **Fix hotstart** patch.
- **Hidden maps** / **Hide this map (all files)** — hide maps from the symbol list (ships a default
  list of 241).
- **Codeblock: N (type)** — pick the tuning codeblock the shortcuts and tools act on.

Checksums are auto-corrected before an ECU write, and the fast diag patch checks firmware
compatibility first. Not included (full suite only): Multimap / Rolling launch, NLS, Fault codes.

## Quick start

1. **Open** your ECU `.bin` (read it first with *Tools → ECU read / write*, or use a known-good dump).
2. *Tools → **Fast diag patch*** → the popup confirms the firmware is compatible. Yes = fast group 96
   + faster timing. Keep `fastdiag_vars.txt` (`fastdiag_vars_vm.txt` for an EDC15VM+): the live logger decodes the block with it.
3. The suite corrects the checksums. **Keep the original `.bin`.** Flash the patched file
   (*ECU read / write*). Test engine-off first.
4. *Tools → **Log viewer / live*** → put `96` in Groups, press **Live**.

Never read group 96 with VCDS on a patched ECU (its complements collide with the stream).

## Build

Windows, Visual Studio 2022 Build Tools (or VS 2022) and the **.NET 11 SDK** (for the `kw1281` tool).

```powershell
.\build.ps1
```

This compiles `VAGSuite.exe` into `bin\Release\` (sources in `src\`, third-party DLLs in `src\lib\`) and publishes the
bundled `kw1281` tool (the `src\kw1281\` folder) next to it as `kw1281.exe`. The license compiler and the
localized satellite assemblies are skipped (only the Build Tools are required, not the full .NET
Framework SDK).

`.\installer\build-installer.ps1` then builds the installer (`dist\VAGEDCSuitePlus-Setup-*.exe`) with
[Inno Setup](https://jrsoftware.org/isinfo.php) 6 or 7. Release builds are made by
`.github/workflows/release.yml`, which stamps the release version into `VAGSuite.exe`
(`build.ps1 -Version`) so the updater can compare it with the latest GitHub release.

## Credits & license

- **VAGSuite** — the original EDC editor by Dilemma and the ecuconnections.com / chiptuners.org
  community.
- **kw1281** — K-line flash tool, a fork of [gmenounos/kw1281test](https://github.com/gmenounos/kw1281test)
  (MIT, © Greg Menounos / BitFab), bundled in `src\kw1281\`.
- EDC15P V4.1 checksum from the open-source VAGEDCSuite project.

See `LICENSE`.

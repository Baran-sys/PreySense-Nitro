# Nitro AN515-58 (`Jimny_ADH` / Compal `IH50A`) — EC 2.12 Reverse-Engineering Research

**Target Hardware:** Acer Nitro 5 `AN515-58` (`Jimny_ADH`, Compal `IH51A` / `HH514`, RTX 30/40 series)  
**BIOS Capsule:** `BIOS_2.21_IH51A.FD` / `BIOS_2.21_HH514.FD` (Windows Update `UEFI\RES_{46158A74-BE8F-4277-A98E-7F1DE712B2B9}`)  
**EC Firmware:** `EC 2.12` (`$_IFLASH_EC_IMG_`, 160 KB `0x28000` bytes, Compal project ID `IH50A`, ENE 8051 ISA)  
**SHA-256 (`EC_IH51A.bin` & `EC_HH514.bin`, identical):** `7580EDA0BC7FC1990AF310E36462C92E37077785078E098A17FDAAE3DE2A2C8A`  
**Methodology:** 100% offline ACPI `DSDT` + EC ROM disassembly. Zero live hardware writes performed.

---

## 1. Host MMIO & ACPI EC Mapping (`DSDT`)

Unlike Predator `PHN16S-71` (Quanta `ZBJ-KQ`, `ERAM` @ `0xFE800500`), Compal `Jimny_ADH` maps EC XRAM `0xF400..0xF4FF` to host physical **`0xFE0B0800`** (`OperationRegion(ECMM/PECM/ECCD, SystemMemory, 0xFE0B0800, 0x1000)`):

| Host Physical | EC XRAM | ACPI Field | Width | Purpose |
| :--- | :---: | :---: | :---: | :--- |
| `0xFE0B0811` | `0xF411` | `G2FR` | 16b | GPU2 Fan RPM |
| `0xFE0B0813` | `0xF413` | `C1FR` | 16b | CPU Fan RPM |
| `0xFE0B0815` | `0xF415` | `G1FR` | 16b | GPU Fan RPM |
| `0xFE0B0821` | `0xF421` | *(reserved)* | 8b | GPU Fan Behavior flags (`& 0x30 == 0x30` = Custom) |
| `0xFE0B0822` | `0xF422` | *(reserved)* | 8b | CPU Fan Behavior flags (`& 0x0C == 0x0C` = Custom) |
| `0xFE0B082C` | `0xF42C` | `OPMS` | 8b | Operating Mode (`0x00` Quiet, `0x01` Balanced, `0x04` Performance) |
| `0xFE0B082F` | `0xF42F` | `GPUM` | 8b | GPU Mode |
| `0xFE0B0837` | `0xF437` | `CPUF` | 8b | CPU Custom Fan % (`0..100`) |
| `0xFE0B083A` | `0xF43A` | `GPUF` | 8b | GPU Custom Fan % (`0..100`) |
| `0xFE0B083B` | `0xF43B` | `GPU2` | 8b | GPU2 Custom Fan % (`0..100`) |
| `0xFE0B085C` | `0xF45C` | `FTBL` | 8b | Fan Table index |
| `0xFE0B085D` | `0xF45D` | `ERIB` | 16b | Indirect EC XRAM address register (`FANG`/`FANW` → `EIDR`/`EIDW` via `ECCD` `0xB0`/`0xB1` @ offset `0x5F`) |
| `0xFE0B08AB` | `0xF4AB` | `MODE`/`INIT`/`FAN1`/`FAN2` | 8b | Bit 3 (`0x08`) = `INIT` (Auto thermal control enable) |
| `0xFE0B08B0` | `0xF4B0` | `CTMP` | 8b | CPU Temperature (°C) |
| `0xFE0B08B2` | `0xF4B2` | `EST3` | 8b | External Sensor 3 (°C) |
| `0xFE0B08B6` | `0xF4B6` | `EST1` | 8b | External Sensor 1 (°C) |
| `0xFE0B08B7` | `0xF4B7` | `EST2` | 8b | External Sensor 2 (°C) |
| `0xFE0B08FA` | `0xF4FA` | `DBPL` | 8b | Dynamic Boost Power Limit |

---

## 2. Why Nitro AN515-58 Fans Rarely Stop Spinning (ROM Thermal Tables)

The master thermal directory sits at ROM **`0x05C51`** (8-byte records referencing 60-byte tables = **10 stages × 6 bytes**: `[Fall°C, Rise°C, TargetRpm/100, b3, b4, b5]`).

### Factory Balanced CPU Table (`ROM 0x4A7D`)

| Stage | Fall °C (Retreat) | Rise °C (Advance) | Target RPM |
| :---: | :---: | :---: | :---: |
| 0 | 0 °C | **45 °C** | **0 RPM** |
| 1 | **32 °C** | 55 °C | **1,800 RPM** |
| 2 | 40 °C | 60 °C | 2,000 RPM |
| 3 | 45 °C | 65 °C | 2,200 RPM |
| 4 | 50 °C | 70 °C | 2,400 RPM |
| 5 | 55 °C | 75 °C | 2,500 RPM |
| 6 | 60 °C | 82 °C | 2,700 RPM |
| 7 | 65 °C | 86 °C | 3,200 RPM |
| 8 | 75 °C | 90 °C | 3,600 RPM |
| 9 | 80 °C | 100 °C | 3,900 RPM |

* **Quiet CPU (`0x498D`)**: Rise `45 °C` (1,800 RPM), Fall `35 °C` (0 RPM), max `3,200 RPM` at 93–100 °C.
* **Performance CPU (`0x4B6D`)**: Rise `45 °C` (**3,200 RPM**), Fall `35 °C` (0 RPM), max `7,300 RPM` at 97–110 °C.
* **GPU Quiet (`0x43ED`) / Balanced (`0x44DD`)**: Rise `45 °C` (1,800 RPM), Fall `35 °C` (0 RPM).

Because Alder Lake-H CPUs cross **45 °C** almost immediately and practically never cool down to **32–35 °C** in normal ambient rooms, Stage 0 (`0 RPM`) is effectively unreachable after boot in factory Auto.

---

## 3. WMI Custom Fan Disassembly Findings (`0x15175`, `0x16823`, `0x155B2`)

1. **10-Gear Quantization (`0x15175`, `0x1517F`):** Both `CPUF` (`0xF437`) and `GPUF` (`0xF43A`) are integer-divided by `10` (`DIV AB` with `B = 0x0A`). Inputs `1..9%` map to gear `0` (identical to Auto).
2. **Boost-Over-Auto Floor (`0x16823..0x1686A`, `0x15617`, `0x15702`):**
   - `step = (100 - auto) / 10`
   - `boost = (gear == 10) ? (100 - auto) : step * gear`
   - `final = max(auto, auto + boost)`
   - WMI Custom can **never** command a fan speed lower than the factory Auto target (`XRAM[0xF502]` / `XRAM[0xF529]`).
3. **10% Kick-Zone Hardcode (`0x155E4..0x155F6`, `0x156CF..0x156E1`):**
   - When `auto == 0` and `gear == 1` (`10..19%`), the EC writes **`0x1E` (`30` ≈ 3,000 RPM)** instead of a low speed. This explains the observed sudden jump from silent Auto straight into a high manual RPM gear on Nitro devices.

---

## 4. Architectural Difference vs. Predator `PHN16S-71` & Future Direct-EC Path

* Unlike `PHN16S-71` (`ZBJ-KQ`), `IH50A` EC 2.12 reads its 60-byte thermal tables directly from Flash ROM (`MOVC A, @A+DPTR`) — there is **no** mutable XRAM stage table.
* However, `IH50A` contains a built-in Compal direct manual override (`0x16239..0x162B5`) driving an 80-step (`0..79`) PWM lookup table (`ROM 0x07C4C`, `0%..100%`):
  - **Fan 1 (CPU) struct `0xF500` (39 B):** `0xF525` = direct level (`0..79`, `0` = stopped), `0xF506` bit 4 (`0x10`) = manual override enable.
  - **Fan 2 (GPU) struct `0xF527` (39 B):** `0xF54C` = direct level (`0..79`, `0` = stopped), `0xF52D` bit 4 (`0x10`) = manual override enable.
  - **Auto restore (`0x16216`):** Set `0xF4AB |= 0x08` (`INIT`), clear `0xF347 &= ~0x04`, zero `0xF525`/`0xF502`/`0xF54C`/`0xF529` and clear `0xF506`/`0xF52D` bit 4.
  - **Tachometer reporting (`0x1677A..0x16804`):** When direct level is `0`, `0xF506`/`0xF52D` override bits are clear, and neither Custom nor Max is active, the EC reports `C1FR`/`G1FR = 0`; otherwise live tachometer feedback is published to `0xF413..0xF416`.

### Live Read-Only Hardware Verification (Stage 1 — Passed, 2026-12-09)
Verified on live `Nitro AN515-58` / `Jimny_ADH` / `BIOS V2.21` / `EC 2.12` via `CompalEcMmioReader` (100% read-only, zero writes):
* `DSDT` `ECMM/PECM` confirmed at **`0xFE0B0800`** (length `0x1000`).
* **Zero-delta WMI ↔ MMIO parity:** `C1FR = 2586 RPM`, `G1FR = 2884 RPM`, `CTMP = 48 °C` (`delta = 0` against WMI `GetGamingSysInfo`); `EST1 = 49 °C`, `EST2 = 44 °C`, `INIT = 1 (Auto)`.
* **Live WMI kick-zone observed:** In Quiet mode (`OPMS = 0x00`) at `48 °C`, `CPUF = 10%` drove `Fan1 AutoTarget = 0x1E` (`3,000 RPM`), confirming the disassembled `10%` kick-zone behavior.
* **Extended `+0x100` (`0xFE0B0900..0xFE0B094F`) = `DistinctNonTrivial`:** EC XRAM `0xF500..0xF54F` is **directly linearly mapped in MMIO** (no `ERIB`/`ECCD` mailbox required):
  - `Fan1 (0xFE0B0900)`: `AutoTarget (0xF502) = 0x1E`, `Flags (0xF506) = 0x05` (boot low nibble `0x05`, bit 4 override = `False`), `DirectLvl (0xF525) = 25/79` (matching live `2,586 RPM`).
  - `Fan2 (0xFE0B0927)`: `AutoTarget (0xF529) = 0x22`, `Flags (0xF52D) = 0x00` (bit 4 override = `False`), `DirectLvl (0xF54C) = 28/79` (matching live `2,884 RPM`).

### Live Stage 2 Direct-EC Write Verification (PASSED, 2026-12-09)
Verified on live `Nitro AN515-58` / `Jimny_ADH` / `BIOS V2.21` / `EC 2.12` via `CompalDirectEcFanController`:
* Direct host MMIO writes to `0xFE0B0900..0xFE0B09FF` (`0xF500..0xF5FF`) are hardware read-only; writes MUST go through the official Acer DSDT `FANW`/`EIDW` mailbox (`ERIB` @ `+0x5D/+0x5E`, `ECCD` @ `+0x582` `ECTB`/`ECTE`, `+0x58B` `ECMD=0xB1`, `+0x58C` `EDT1=0x5F`, `+0x58D` `EDT2=value`), while `INIT` (`0xFE0B08AB` bit 3) is directly writable and MUST be cleared **before** programming `0xF525`/`0xF54C` (matching EC ROM `0x16249`).
* **Live hardware telemetry proof:**
  - Baseline Auto (`INIT=1`): `CPU = 2,479 RPM (24/79)`, `GPU = 2,586 RPM (25/79)`, `CTMP = 51 °C`
  - Below-factory-Auto (`15/79`, `INIT=0`): `GPU = 1,463 RPM (15/79)` (below factory 1,800 RPM floor!)
  - True 0 RPM stop (`0/79`, `INIT=0`): **`CPU = 0 RPM (0/79)`**, **`GPU = 0 RPM (0/79)`**, `CTMP = 49 °C`
  - Clean `RestoreAuto()` (`INIT=1`): EC immediately resumed Auto control (`24/79`, `25/79`) with zero glitch.
* Production safety enforcement in `CompalDirectEcFanController` + `MainViewModel`: opt-in toggle (`UseDirectEcFanControl`, default `false`), 5-gate hardware qualification (`AN515-58` + `Jimny_ADH` + `EC 2.12` + `ECMM @ 0xFE0B0800` + `DistinctNonTrivial`), thermal emergency restore (`CPU >= 88 °C` / `GPU >= 82 °C`), suspend (`PowerModes.Suspend`), app exit (`Dispose` + `ProcessExit`), and calibration/mode-switch auto-restore.

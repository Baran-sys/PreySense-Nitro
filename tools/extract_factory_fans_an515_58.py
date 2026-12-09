"""Offline decoder for the verified Acer Nitro AN515-58 (Compal IH50A) EC 2.12 layout.

Reads an official Acer BIOS capsule (BIOS_2.21_IH51A.FD / BIOS_2.21_HH514.FD) or an
extracted 160 KB EC 2.12 binary. Never accesses live hardware. Unknown firmware layouts
are rejected rather than interpreted as fan defaults.
"""
import argparse
import csv
import hashlib
import json
from pathlib import Path

EXPECTED_EC_SIZE = 0x28000
EXPECTED_EC_SHA256 = "7580eda0bc7fc1990af310e36462c92e37077785078e098a17fdaae3de2a2c8a"
IFLASH_EC_MARKER = b"$_IFLASH_EC_IMG_"

# Verified 60-byte (10 stages x 6 bytes: fall_c, rise_c, rpm_x100, b3, b4, b5) ROM tables
# referenced by the master directory at 0x05C51 (primary SKU id=0x16, sensor class 0x12).
KNOWN_TABLES = [
    ("Quiet", "CPU", 0x498D),
    ("Balanced", "CPU", 0x4A7D),
    ("Performance", "CPU", 0x4B6D),
    ("Quiet", "GPU", 0x43ED),
    ("Balanced", "GPU", 0x44DD),
    ("Performance", "GPU", 0x45CD),
]

STAGES = 10
STRIDE = 6


def extract_ec_payload(image: bytes) -> tuple[int, bytes]:
    if len(image) == EXPECTED_EC_SIZE and image[0x4000:0x400B] == bytes.fromhex("C1021241000C4948353041"):
        return 0, image

    pos = image.find(IFLASH_EC_MARKER)
    if pos < 0 or pos + 24 + EXPECTED_EC_SIZE > len(image):
        raise ValueError("Verified $_IFLASH_EC_IMG_ header for IH50A EC 2.12 not found.")

    img_size = int.from_bytes(image[pos + 20:pos + 24], "little")
    if img_size != EXPECTED_EC_SIZE:
        raise ValueError(f"Unexpected EC image size 0x{img_size:X}; expected 0x{EXPECTED_EC_SIZE:X}.")

    payload_offset = pos + 24
    ec = image[payload_offset:payload_offset + img_size]
    if ec[0x4000:0x400B] != bytes.fromhex("C1021241000C4948353041"):
        raise ValueError("EC header mismatch; refusing unsupported Nitro firmware layout.")
    return payload_offset, ec


def decode(image: bytes) -> dict:
    payload_offset, ec = extract_ec_payload(image)
    ec_sha = hashlib.sha256(ec).hexdigest()
    if ec_sha != EXPECTED_EC_SHA256:
        raise ValueError(f"EC SHA-256 mismatch ({ec_sha}); refusing unverified EC revision.")

    profiles = []
    for mode, sensor, offset in KNOWN_TABLES:
        stages = []
        for idx in range(STAGES):
            raw = ec[offset + idx * STRIDE:offset + (idx + 1) * STRIDE]
            fall_c, rise_c, rpm_hundreds, b3, b4, b5 = raw
            if max(fall_c, rise_c) > 127 or rpm_hundreds > 100:
                raise ValueError(f"Invalid stage bytes at 0x{offset + idx * STRIDE:X}.")
            stages.append(dict(
                stage=idx,
                fall_c=fall_c,
                rise_c=rise_c,
                target_rpm=rpm_hundreds * 100,
                flags_raw=[b3, b4, b5],
                raw_hex=raw.hex(),
            ))
        profiles.append(dict(
            mode=mode,
            sensor=sensor,
            rom_offset=hex(offset),
            stages=stages,
        ))

    return dict(
        model="Acer Nitro AN515-58 (Jimny_ADH / IH51A / HH514)",
        ec_project="IH50A",
        ec_version="2.12",
        ec_isa="ENE 8051",
        source_sha256=hashlib.sha256(image).hexdigest(),
        ec_payload_offset=hex(payload_offset),
        ec_sha256=ec_sha,
        mmio_base="0xFE0B0800",
        xram_window="0xF400..0xF4FF",
        wmi_custom_gear_step_percent=10,
        wmi_kick_zone_gear1_target_rpm=3000,
        provenance="Offline BIOS capsule extraction; no live hardware access.",
        profiles=profiles,
    )


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("firmware", type=Path, help="Path to BIOS_2.21_IH51A.FD, BIOS_2.21_HH514.FD, or EC_IH51A.bin")
    parser.add_argument("output", type=Path, help="Output directory for JSON and CSV tables")
    args = parser.parse_args()

    result = decode(args.firmware.read_bytes())
    args.output.mkdir(parents=True, exist_ok=True)
    (args.output / "an515-58-factory-fan-tables.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")

    columns = ["mode", "sensor", "stage", "fall_c", "rise_c", "target_rpm", "raw_hex"]
    with (args.output / "an515-58-factory-fan-tables.csv").open("w", newline="", encoding="utf-8") as stream:
        writer = csv.DictWriter(stream, fieldnames=columns)
        writer.writeheader()
        for profile in result["profiles"]:
            for st in profile["stages"]:
                writer.writerow(dict(
                    mode=profile["mode"],
                    sensor=profile["sensor"],
                    stage=st["stage"],
                    fall_c=st["fall_c"],
                    rise_c=st["rise_c"],
                    target_rpm=st["target_rpm"],
                    raw_hex=st["raw_hex"],
                ))
    print(f"Decoded {len(result['profiles'])} Nitro AN515-58 EC {result['ec_version']} tables.")


if __name__ == "__main__":
    main()

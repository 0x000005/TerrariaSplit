"""Exercise the real ABI8 library, both versions, full P97 and affinity degradation."""
import argparse
import ctypes
import json
import os
from pathlib import Path


class Requirements(ctypes.Structure):
    _pack_ = 4
    _fields_ = [("struct_size", ctypes.c_uint32)] + [(name, ctypes.c_int32) for name in (
        "pyramid_item_mask", "pyramid_gold_minimum", "pyramid_maximum_depth",
        "crimson_maximum_distance", "jungle_minimum_y", "jungle_item_mask",
        "life_crystal_minimum", "spelunker_potion_minimum", "featherfall_potion_minimum",
        "starfury_maximum_distance", "finch_staff_maximum_distance", "world_size", "evil",
        "terraria_version", "dungeon_entrance_mask", "tree_score_minimum", "hook_gem_mask")]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--library", required=True)
    parser.add_argument("--seed", default="0")
    parser.add_argument("--output")
    args = parser.parse_args()
    library = ctypes.CDLL(str(Path(args.library).resolve()))
    library.TerrariaSplitWorldFilterGetAbiVersion.restype = ctypes.c_int32
    assert library.TerrariaSplitWorldFilterGetAbiVersion() == 8
    assert ctypes.sizeof(Requirements) == 72
    analyze = library.TerrariaSplitWorldFilterAnalyze
    analyze.argtypes = [ctypes.c_char_p, ctypes.c_int32, ctypes.c_int32, ctypes.c_char_p,
                        ctypes.c_int32, ctypes.POINTER(Requirements), ctypes.c_uint32,
                        ctypes.POINTER(ctypes.c_void_p), ctypes.POINTER(ctypes.c_int32)]
    analyze.restype = ctypes.c_int32
    free = library.TerrariaSplitWorldFilterFree
    free.argtypes = [ctypes.c_void_p]
    free.restype = None
    generation_ids = {
        1458: "terraria-1.4.5.8-win32-d5f79871fb8b07aac28253a2111ff195eb5dd3e63af7836949829119314d4815",
        1461: "terraria-1.4.6.1-win32-dd2ea7e3198cfa11ed7c33654f97a0c8efb67ec36f861f817036e9d10d98f9c0",
    }
    seed = args.seed.encode("utf-8")
    results = []

    def call(version, threads, size=72):
        request = f"linux-abi8-{version}-{threads}-{len(results)}".encode("utf-8")
        requirements = Requirements(struct_size=size, life_crystal_minimum=1,
                                    world_size=1, evil=2, terraria_version=version)
        response = ctypes.c_void_p()
        length = ctypes.c_int32()
        status = analyze(seed, len(seed), 0, request, len(request), ctypes.byref(requirements),
                         threads, ctypes.byref(response), ctypes.byref(length))
        try:
            if size != 72:
                assert status == 1 and not response.value and length.value == 0
                return
            assert status == 0 and response.value and length.value > 0, (status, length.value)
            result = json.loads(ctypes.string_at(response, length.value))
        finally:
            if response.value:
                free(response)
        expected_version = "1.4.5.8" if version == 1458 else "1.4.6.1"
        assert result["protocolVersion"] == 8
        assert result["requestId"] == request.decode("utf-8")
        assert result["terrariaVersion"] == expected_version
        assert result["compatibilityId"] == f"terraria-{expected_version}-resource-judge-filter-v8-dungeon-tree-hook-v2-resource-union"
        assert result["generationCompatibilityId"] == generation_ids[version]
        assert result["status"] == "Complete", result
        assert result["decision"] in ("Accepted", "Rejected"), result
        assert result["plannedEndPass"] == result["checkpointPassIndex"] == 97, result
        assert result["executionPath"] == "FullPrefix" and not result["earlyRejected"], result
        assert result["requestedThreads"] == threads
        available = result["availableThreads"]
        expected_threads = min(max(1, min(6, available * 3 // 4)) if threads == 0 else threads, available, 6)
        assert result["threads"] == expected_threads, result
        results.append(result)
        print(json.dumps(result, ensure_ascii=False), flush=True)
        return result

    call(1461, 1, size=60)
    for version in (1458, 1461):
        single = call(version, 1)
        automatic = call(version, 0)
        for key in ("seedText", "decision", "reason", "plannedEndPass", "checkpointPassIndex",
                    "executionPath", "earlyRejected", "terrariaVersion", "compatibilityId", "generationCompatibilityId"):
            assert single[key] == automatic[key], (key, single, automatic)
    if hasattr(os, "sched_getaffinity"):
        original = os.sched_getaffinity(0)
        try:
            os.sched_setaffinity(0, {min(original)})
            limited = call(1461, 8)
            assert limited["availableThreads"] == limited["threads"] == 1, limited
        finally:
            os.sched_setaffinity(0, original)
    report = {"abiVersion": 8, "requirementsBytes": 72, "old60ByteInputRejected": True, "results": results}
    if args.output:
        destination = Path(args.output)
        destination.parent.mkdir(parents=True, exist_ok=True)
        destination.write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()

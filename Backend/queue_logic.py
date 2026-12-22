from collections import deque
from typing import Any, Iterable, Optional

# Fixed 4-slot P1 scheduling cycle matching D1 & D2 anti-starvation rules
CYCLE_SLOTS = ("RETURN", "APPT", "APPT", "WALKIN")


def _classify_group(visit: dict[str, Any]) -> Optional[str]:
    trang_thai = visit.get("trangThai")
    if trang_thai == "QUAY_LAI_P1":
        return "RETURN"
    if trang_thai == "CHO_P1":
        loai = visit.get("loaiHang")
        if loai == "APPT":
            return "APPT"
        if loai == "WALKIN":
            return "WALKIN"
    return None


def _sort_key(visit: dict[str, Any]) -> tuple[int, int]:
    return (int(visit.get("thuTuTrongNhom", 0)), int(visit.get("luotKhamId", 0)))


def _group_buckets(visits: Iterable[dict[str, Any]]) -> dict[str, deque[dict[str, Any]]]:
    grouped: dict[str, list[dict[str, Any]]] = {
        "RETURN": [],
        "APPT": [],
        "WALKIN": [],
    }
    for visit in visits:
        group = _classify_group(visit)
        if group is not None:
            grouped[group].append(visit)

    return {
        name: deque(sorted(items, key=_sort_key))
        for name, items in grouped.items()
    }


def _strip_internal_fields(visit: dict[str, Any]) -> dict[str, Any]:
    cleaned = dict(visit)
    cleaned.pop("thuTuTrongNhom", None)
    return cleaned


def build_p1_queue(visits: Iterable[dict[str, Any]], cycle_idx: int) -> list[dict[str, Any]]:
    buckets = _group_buckets(visits)
    cur_idx = int(cycle_idx) % len(CYCLE_SLOTS)
    ordered: list[dict[str, Any]] = []
    pos = 1

    while buckets["RETURN"] or buckets["APPT"] or buckets["WALKIN"]:
        for step in range(len(CYCLE_SLOTS)):
            slot = (cur_idx + step) % len(CYCLE_SLOTS)
            group = CYCLE_SLOTS[slot]
            if buckets[group]:
                item = _strip_internal_fields(buckets[group].popleft())
                item["queuePos"] = pos
                ordered.append(item)
                pos += 1
                cur_idx = (slot + 1) % len(CYCLE_SLOTS)
                break

    return ordered


def pick_next_p1(
    visits: Iterable[dict[str, Any]],
    cycle_idx: int,
) -> tuple[Optional[dict[str, Any]], int]:
    buckets = _group_buckets(visits)
    cur_idx = int(cycle_idx) % len(CYCLE_SLOTS)

    for step in range(len(CYCLE_SLOTS)):
        slot = (cur_idx + step) % len(CYCLE_SLOTS)
        group = CYCLE_SLOTS[slot]
        if buckets[group]:
            chosen = _strip_internal_fields(buckets[group].popleft())
            new_cycle_idx = (slot + 1) % len(CYCLE_SLOTS)
            return chosen, new_cycle_idx

    return None, cur_idx

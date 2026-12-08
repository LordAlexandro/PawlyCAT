#!/usr/bin/env python3
"""Tri-locale JSON patch, removal, and consistency check tool for PawlyCAT."""

from __future__ import annotations

import argparse
import json
import pathlib
import sys
from typing import Any

LOCALES = ("zh-CN", "en-US", "es-ES")
LOCALE_ALIASES = {
    "zh-CN": "zh-CN",
    "zh": "zh-CN",
    "en-US": "en-US",
    "en": "en-US",
    "es-ES": "es-ES",
    "es": "es-ES",
}


def default_locales_dir() -> pathlib.Path:
    return pathlib.Path(__file__).resolve().parent.parent / "src" / "PawlyCAT.Desktop" / "Assets" / "Locales"


def load_locale_file(path: pathlib.Path) -> tuple[dict[str, str], str]:
    raw = path.read_bytes()
    newline = "\r\n" if b"\r\n" in raw else "\n"
    try:
        data = json.loads(raw.decode("utf-8-sig"))
    except Exception as exc:
        raise ValueError(f"{path}: invalid JSON ({exc})") from exc

    if not isinstance(data, dict):
        raise ValueError(f"{path}: root must be a JSON object")

    non_str = [k for k, v in data.items() if not isinstance(k, str) or not isinstance(v, str)]
    if non_str:
        raise ValueError(f"{path}: non-string entries found for keys: {', '.join(map(str, non_str[:5]))}")

    return dict(data), newline


def save_locale_file(path: pathlib.Path, data: dict[str, str], newline: str) -> None:
    text = json.dumps(data, ensure_ascii=False, indent=2) + "\n"
    if newline == "\r\n":
        text = text.replace("\r\n", "\n").replace("\n", "\r\n")
    path.write_bytes(text.encode("utf-8"))


def normalize_patch(raw_patch: Any, allow_partial: bool) -> dict[str, dict[str, str]]:
    if not isinstance(raw_patch, dict):
        raise ValueError("Patch root must be a JSON object.")

    if not raw_patch:
        return {loc: {} for loc in LOCALES}

    per_locale: dict[str, dict[str, str]] = {loc: {} for loc in LOCALES}

    top_keys = list(raw_patch.keys())
    all_locale_keys = all(k in LOCALE_ALIASES for k in top_keys)

    if all_locale_keys:
        # Locale-centric: {"zh-CN": {"Loc.A": "..."}, ...}
        for raw_loc, mapping in raw_patch.items():
            canonical = LOCALE_ALIASES[raw_loc]
            if not isinstance(mapping, dict):
                raise ValueError(f"Patch entry for locale '{raw_loc}' must be an object.")
            for k, v in mapping.items():
                if not isinstance(k, str) or not isinstance(v, str):
                    raise ValueError(f"Locale '{raw_loc}' key '{k}' must map string -> string.")
                per_locale[canonical][k] = v

        if not allow_partial:
            all_keys = set().union(*(m.keys() for m in per_locale.values()))
            for k in sorted(all_keys):
                missing = [loc for loc in LOCALES if k not in per_locale[loc]]
                if missing:
                    raise ValueError(f"Key '{k}' is missing locales: {', '.join(missing)} (use --allow-partial to override).")
    else:
        # Key-centric: {"Loc.Section.Key": {"zh-CN": "...", "en-US": "...", "es-ES": "..."}}
        for key, translations in raw_patch.items():
            if not isinstance(key, str) or not isinstance(translations, dict):
                raise ValueError(f"Patch entry for key '{key}' must be an object of locale -> text.")

            resolved: dict[str, str] = {}
            for raw_loc, text in translations.items():
                if raw_loc not in LOCALE_ALIASES:
                    raise ValueError(f"Key '{key}' has unknown locale '{raw_loc}'. Expected one of {', '.join(LOCALES)} (or zh/en/es).")
                if not isinstance(text, str):
                    raise ValueError(f"Key '{key}' locale '{raw_loc}' value must be a string.")
                canonical = LOCALE_ALIASES[raw_loc]
                if canonical in resolved:
                    raise ValueError(f"Key '{key}' specifies '{canonical}' multiple times.")
                resolved[canonical] = text

            if not allow_partial:
                missing = [loc for loc in LOCALES if loc not in resolved]
                if missing:
                    raise ValueError(f"Key '{key}' is missing locales: {', '.join(missing)} (use --allow-partial to override).")

            for loc, text in resolved.items():
                per_locale[loc][key] = text

    return per_locale


def two_segment_prefix(key: str) -> str | None:
    parts = key.split(".")
    if len(parts) >= 2:
        return f"{parts[0]}.{parts[1]}."
    return None


def apply_updates_preserving_order(
    original: dict[str, str],
    updates: dict[str, str],
    removals: set[str],
) -> tuple[dict[str, str], int, int, int]:
    items = [(k, v) for k, v in original.items() if k not in removals]
    removed_count = len(original) - len(items)

    index_by_key = {k: idx for idx, (k, _) in enumerate(items)}
    updated_count = 0
    to_insert: list[tuple[str, str]] = []

    for k, v in updates.items():
        if k in removals:
            continue
        if k in index_by_key:
            idx = index_by_key[k]
            if items[idx][1] != v:
                items[idx] = (k, v)
                updated_count += 1
        else:
            to_insert.append((k, v))

    # Group new keys by 2-segment prefix; insert after the last existing key with that prefix.
    # Iterating in reverse order of prefix insertion or tracking dynamic offset keeps batch order intact.
    for k, v in to_insert:
        prefix = two_segment_prefix(k)
        insert_pos = len(items)
        if prefix is not None:
            for idx in range(len(items) - 1, -1, -1):
                if items[idx][0].startswith(prefix):
                    insert_pos = idx + 1
                    break
        items.insert(insert_pos, (k, v))

    return dict(items), len(to_insert), updated_count, removed_count


def check_locales(locales_data: dict[str, dict[str, str]]) -> tuple[bool, list[str]]:
    errors: list[str] = []
    key_sets = {loc: set(data.keys()) for loc, data in locales_data.items()}
    all_keys = set().union(*key_sets.values())

    for loc in LOCALES:
        missing = sorted(all_keys - key_sets[loc])
        if missing:
            sample = ", ".join(missing[:10])
            suffix = f" (+{len(missing) - 10} more)" if len(missing) > 10 else ""
            errors.append(f"{loc} missing {len(missing)} key(s): {sample}{suffix}")

    return len(errors) == 0, errors


def parse_args(argv: list[str]) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Synchronize and validate PawlyCAT tri-locale JSON files.")
    parser.add_argument("--locales-dir", type=pathlib.Path, default=default_locales_dir(), help="Path to Assets/Locales directory.")
    source = parser.add_mutually_exclusive_group()
    source.add_argument("--patch", type=pathlib.Path, help="Path to JSON patch file.")
    source.add_argument("--stdin", action="store_true", help="Read JSON patch from stdin.")
    parser.add_argument("--remove", nargs="+", default=[], metavar="KEY", help="Remove one or more keys from all locales.")
    parser.add_argument("--check", action="store_true", help="Validate key parity and flat string structure across all locales.")
    parser.add_argument("--allow-partial", action="store_true", help="Allow patches that omit some locales for a key.")
    parser.add_argument("--dry-run", action="store_true", help="Preview changes without modifying files.")
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv if argv is not None else sys.argv[1:])
    locales_dir: pathlib.Path = args.locales_dir

    loaded: dict[str, dict[str, str]] = {}
    newlines: dict[str, str] = {}
    paths: dict[str, pathlib.Path] = {}

    try:
        for loc in LOCALES:
            path = locales_dir / f"{loc}.json"
            if not path.is_file():
                raise FileNotFoundError(f"Missing locale file: {path}")
            data, nl = load_locale_file(path)
            loaded[loc] = data
            newlines[loc] = nl
            paths[loc] = path

        per_locale_updates: dict[str, dict[str, str]] = {loc: {} for loc in LOCALES}
        if args.patch is not None or args.stdin:
            raw_text = sys.stdin.read() if args.stdin else args.patch.read_text(encoding="utf-8-sig")
            raw_patch = json.loads(raw_text)
            per_locale_updates = normalize_patch(raw_patch, allow_partial=args.allow_partial)

        removals = set(args.remove)
        has_mutations = bool(removals) or any(per_locale_updates.values())

        if has_mutations:
            summary_parts: list[str] = []
            for loc in LOCALES:
                updated_dict, added, updated, removed = apply_updates_preserving_order(
                    loaded[loc],
                    per_locale_updates[loc],
                    removals,
                )
                loaded[loc] = updated_dict
                if not args.dry_run:
                    save_locale_file(paths[loc], updated_dict, newlines[loc])
                summary_parts.append(f"{loc}(+{added}/~{updated}/-{removed}, total={len(updated_dict)})")
            prefix = "[dry-run] " if args.dry_run else ""
            print(f"{prefix}Locales merged: " + ", ".join(summary_parts))

        if args.check or not has_mutations:
            ok, errors = check_locales(loaded)
            if not ok:
                for err in errors:
                    print(f"ERROR: {err}", file=sys.stderr)
                return 1
            count = len(loaded[LOCALES[0]])
            print(f"Locales OK: {count} keys synchronized across {', '.join(LOCALES)}.")

        return 0
    except Exception as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())

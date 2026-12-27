#!/usr/bin/env python3
"""Builds src/HamQso.Spots.Domain/Data/cty_areas.json (DXCC entity, continent and CQ
zone of every prefix and `=CALL` of the app's cty.csv, B633) from the data migration
of private.cty_areas in the backend, so that the rule that reads cty.csv stays in one
place (ham_qso_supabase/scripts/build_cty_areas.mjs). Re-run when the app's cty.csv
changes, after that script.

  python3 scripts/build_cty_areas.py [path/to/the_migration.sql]
"""
import json
import sys
from pathlib import Path

root = Path(__file__).resolve().parent.parent
default = root / "../ham_qso_supabase/supabase/migrations/20270101007610_f09_cty_areas_data.sql"
src = Path(sys.argv[1]) if len(sys.argv) > 1 else default
out = root / "src/HamQso.Spots.Domain/Data/cty_areas.json"

rows = json.loads(src.read_text(encoding="utf-8").split("$cty$")[1])
out.write_text("[\n" + ",\n".join(json.dumps(r, separators=(",", ":")) for r in rows) + "\n]\n", encoding="utf-8")
print(f"{len(rows)} rows -> {out}")

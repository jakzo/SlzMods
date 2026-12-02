"""Offline analysis of the Debug input recorder's samples and fixed replay."""
import csv
import json
import sys
from collections import Counter
from pathlib import Path

directory = Path(sys.argv[1])
metadata = json.loads((directory / 'metadata.json').read_text())
frequency = metadata['stopwatchFrequency']
with (directory / 'inputs.csv').open(newline='') as stream:
    rows = list(csv.DictReader(stream))
for row in rows:
    for field in ('observed', 'event', 'target', 'action', 'source', 'value', 'error', 'frame'):
        row[field] = int(row[field])
rows.sort(key=lambda row: row['observed'])
ticks = [row for row in rows if row['kind'] == 'Fixed' and row['target'] > 0]
counts = Counter(row['kind'] for row in rows)
errors, notes = [], []
matches = []

for row in rows:
    kind = row['kind']
    if kind not in ('JumpRelease', 'SlowEdge', 'SlowToggle'):
        continue
    if row['target'] < row['event']:
        errors.append(f'{kind} replayed before event {row["event"]}')
    if kind == 'SlowToggle':
        expected = row['event'] - frequency // 4
        sources = ('CapturedSlow', 'LiveSlow')
        value = 1
    else:
        expected = row['event']
        sources = ('CapturedJump', 'LiveJump') if kind == 'JumpRelease' else ('CapturedSlow', 'LiveSlow')
        value = 1 if kind == 'JumpRelease' else row['value']
    candidates = [source for source in rows if source['kind'] in sources
                  and source['event'] == expected and source['value'] == value
                  and source['observed'] <= row['observed']]
    if not candidates:
        errors.append(f'{kind} has no matching captured/live event at {expected}')
        continue
    source = next((candidate for candidate in candidates if candidate['kind'].startswith('Captured')), candidates[0])
    eligible = next((tick for tick in ticks if tick['observed'] >= source['observed']
                     and tick['target'] >= row['event']), None)
    if eligible is None or eligible['target'] != row['target']:
        errors.append(f'{kind} was not assigned to its first eligible computed tick: {row["event"]}')
    matches.append({
        'kind': kind, 'event': row['event'], 'target': row['target'],
        'source': source['kind'], 'quantizationMs': (row['target'] - row['event']) * 1000 / frequency,
    })

native_errors = [row for row in rows if row['kind'] == 'Native' and row['error'] != 0]
if native_errors:
    errors.append(f'{len(native_errors)} native action read failures')
status = (directory / 'status.txt').read_text()
if 'dropped=0' not in status:
    errors.append('capture buffer dropped rows')
if not ticks:
    errors.append('no mapped fixed ticks were recorded')
if not matches:
    errors.append('no replay deliveries were available to validate')
if not counts['JumpRelease']:
    notes.append('no jump releases tested')
if not counts['SlowEdge']:
    notes.append('no slow-motion edges tested')
if not counts['HitchBegin']:
    notes.append('no intentional hitches were recorded')

result = {
    'directory': str(directory.resolve()), 'counts': dict(counts),
    'mappedFixedTicks': len(ticks), 'headUnavailableTicks': sum(tick['error'] != 0 for tick in ticks),
    'deliveriesChecked': len(matches), 'errors': errors, 'notes': notes,
    'deliveries': matches,
    'scope': 'Event/date/first-eligible-tick correlation only. Not a proof of complete native input parity or jump height.',
}
(directory / 'validation.json').write_text(json.dumps(result, indent=2))
print(json.dumps({key: value for key, value in result.items() if key != 'deliveries'}, indent=2))
sys.exit(bool(errors))

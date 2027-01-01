#!/usr/bin/env python3
"""Looks into a map's entities and fixed props without any game files. The # numbers are the ones in the mod's logs.
  python3 scripts/bsp.py grep REGEX MAP.bsp...     entities with a 'key=value' that matches (case ignored)
  python3 scripts/bsp.py class NAME[,NAME] MAP...  entities of a class, and every output that names them
  python3 scripts/bsp.py near X Y RADIUS MAP       entities and static props around a place
"""
import re, struct, sys


def lump(b, n): return struct.unpack_from('<ii', b, 8 + 16 * n)


def entities(b):
    o, l = lump(b, 0)
    for i, e in enumerate(b[o:o + l].decode('latin1').lstrip()[1:].split('\n{')):
        yield i, [(k, v.replace('\x1b', ',')) for k, v in re.findall(r'"([^"]*)"\s+"([^"]*)"', e)]


def static_props(b):
    o, _ = lump(b, 35)
    for i in range(struct.unpack_from('<i', b, o)[0]):
        kind, _, version, at, size = struct.unpack_from('<iHHii', b, o + 4 + 16 * i)
        if kind != 0x73707270 or size == 0: continue
        if version > 11 or b[at + 4:at + 8] == b'LZMA': return
        q = at; n = struct.unpack_from('<i', b, q)[0]; q += 4
        names = [b[q + 128 * k:q + 128 * k + 128].split(b'\0')[0].decode('latin1') for k in range(n)]; q += 128 * n
        q += 4 + 2 * struct.unpack_from('<i', b, q)[0]
        n = struct.unpack_from('<i', b, q)[0]; q += 4
        each = (at + size - q) // n if n else 0
        for k in range(n):
            s = struct.unpack_from('<6fH', b, q + k * each)
            if s[6] < len(names): yield names[s[6]], s[:3], s[3:6]


def show(name, i, kv): print(f'{name} #{i} ' + ' | '.join(f'{k}={v}' for k, v in kv) + '\n')


def main(a):
    if len(a) < 3 or a[0] not in ('grep', 'class', 'near'): sys.exit(__doc__)
    files = a[4:] if a[0] == 'near' else a[2:]
    if not files: sys.exit(__doc__)
    for f in files:
        b = open(f, 'rb').read(); name = re.split(r'[\\/]', f)[-1]
        if b[:4] != b'VBSP': print(f'{name}: not a Source map', file=sys.stderr); continue
        es = list(entities(b))
        if a[0] == 'grep':
            rx = re.compile(a[1], re.I)
            for i, kv in es:
                if rx.search(' | '.join(f'{k}={v}' for k, v in kv)): show(name, i, kv)
        elif a[0] == 'class':
            classes = a[1].lower().split(','); names = set(classes)
            for i, kv in es:
                d = dict(kv)
                if d.get('classname', '').lower() in classes:
                    show(name, i, kv)
                    if d.get('targetname'): names.add(d['targetname'].lower())
            for i, kv in es:
                for k, v in kv:
                    p = v.split(',')
                    if len(p) >= 4 and p[0].lower() in names: print(f"  from #{i} {dict(kv).get('classname')} '{dict(kv).get('targetname', '')}' {k}: {v}")
        else:
            x, y, r = map(float, a[1:4])
            for i, kv in es:
                p = dict(kv).get('origin', '').split()
                if len(p) == 3 and (float(p[0]) - x) ** 2 + (float(p[1]) - y) ** 2 < r * r: show(name, i, kv)
            for model, at, turn in static_props(b):
                if (at[0] - x) ** 2 + (at[1] - y) ** 2 < r * r: print('static', model, [round(v) for v in at], [round(v) for v in turn])


if __name__ == '__main__': main(sys.argv[1:])

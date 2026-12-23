"""Limits the free Omnilingual speech model to the languages Yug speaks.

Usage: python limit-languages.py model.int8.onnx tokens.txt
The model knows 1600 languages and guesses the script. This lowers the final bias of every
token that isn't English, Hindi or Gujarati, so it can't answer in any other script.
"""
import sys
import numpy as np

model, tokens = sys.argv[1:3]
data = bytearray(open(model, "rb").read())
names = {}
for line in open(tokens, encoding="utf-8"):
    name, _, number = line.rstrip("\n").rpartition(" ")
    names[int(number)] = name
ok = lambda c: c.isascii() or "\u0900" <= c <= "\u097f" or "\u0a80" <= c <= "\u0aff" or c in "\u200c\u200d"
blocked = [i for i, n in names.items() if n not in ("<s>", "<pad>", "</s>", "<unk>") and not all(ok(c) for c in n)]
size = 4 * len(names)
name = b"model.final_proj.bias"
found = []
at = data.find(name)
while at >= 0:
    # raw_data: field 9, followed by its length as a varint.
    marker, n = bytearray(b"\x4a"), size
    while n > 127:
        marker.append(n & 127 | 128); n >>= 7
    marker.append(n)
    for start in (data.find(marker, at, at + 64), data.rfind(marker, max(0, at - size - 64), at)):
        if start >= 0: found.append(start + len(marker))
    at = data.find(name, at + 1)
assert len(set(found)) == 1, found
bias = np.frombuffer(bytes(data[found[0]:found[0] + size]), dtype="<f4").copy()
assert np.isfinite(bias).all() and abs(bias).max() < 1000, "unexpected values"
bias[blocked] = -10000
data[found[0]:found[0] + size] = bias.astype("<f4").tobytes()
open(model, "wb").write(data)
print(f"kept {len(names) - len(blocked)} of {len(names)} tokens")

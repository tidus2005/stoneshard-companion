"""Verify every hardcoded RVA and prologue guard in native/Bridge against StoneShard.exe.

Pure Python standard library (zero external packages). Fails non-zero if:
  - Any RVA points to (or inside) a GameMaker Function_Add registration initializer
    (the exact bug class behind 0x51f5e70 in v0.3.36).
  - Any call_builtin / call_instance_builtin / Builtin RVA is not a registered builtin.
  - Any call_script / GameScript / ObjectEvent RVA is not a .pdata GML script/object entry.
  - Any prologue byte array in BridgeStart / enchant.h / highlight.h mismatches StoneShard.exe.
  - Any highlight.h call site does not decode to a direct CALL to scr_check_keyboard_array.
"""
from pathlib import Path
import argparse
import bisect
import mmap
import re
import struct
import sys

from game_path import game_directory

FUNCTION_ADD_RVA = 0x529D2C0
BUILTIN_VAR_ADD_RVA = 0x51C23D0
EXPECTED_SIZE_OF_IMAGE = 0xA257000
EXPECTED_MACHINE = 0x8664
CATASTROPHIC_REGRESSION_RVA = 0x51F5E70


class PE64:
    def __init__(self, path: Path):
        self._f = path.open('rb')
        self.mm = mmap.mmap(self._f.fileno(), 0, access=mmap.ACCESS_READ)
        self.data = memoryview(self.mm)
        pe_off = struct.unpack_from('<I', self.data, 0x3C)[0]
        if self.data[pe_off:pe_off + 4] != b'PE\0\0':
            raise RuntimeError(f'{path} is not a valid PE file.')
        self.machine, num_sec = struct.unpack_from('<HH', self.data, pe_off + 4)
        opt_size = struct.unpack_from('<H', self.data, pe_off + 20)[0]
        opt = pe_off + 24
        self.image_base = struct.unpack_from('<Q', self.data, opt + 24)[0]
        self.size_of_image = struct.unpack_from('<I', self.data, opt + 56)[0]
        self.sections = []
        sec_off = opt + opt_size
        for i in range(num_sec):
            o = sec_off + i * 40
            name = bytes(self.data[o:o + 8]).rstrip(b'\0').decode('ascii', 'replace')
            vsize, va, rsize, roff = struct.unpack_from('<IIII', self.data, o + 8)
            self.sections.append((name, va, vsize, roff, rsize))
        self.sec_by_name = {s[0]: s for s in self.sections}
        _, pva, pvsize, proff, prsize = self.sec_by_name['.pdata']
        raw = self.data[proff:proff + min(pvsize, prsize)]
        self.funcs = [
            (a, b)
            for a, b, _ in struct.iter_unpack('<III', raw[:len(raw) // 12 * 12])
            if a and b
        ]
        self.func_starts = [a for a, _ in self.funcs]
        self.func_start_set = set(self.func_starts)

    def close(self):
        self.data.release()
        self.mm.close()
        self._f.close()

    def rva_to_off(self, rva: int):
        for _, va, vsize, roff, rsize in self.sections:
            if va <= rva < va + rsize:
                return roff + (rva - va)
        return None

    def section_of(self, rva: int):
        for name, va, vsize, roff, rsize in self.sections:
            if va <= rva < va + max(vsize, rsize):
                return name
        return None

    def read_rva(self, rva: int, n: int):
        off = self.rva_to_off(rva)
        if off is None or off + n > len(self.data):
            return None
        return bytes(self.data[off:off + n])

    def cstr_rva(self, rva: int, max_len: int = 160):
        raw = self.read_rva(rva, max_len)
        if not raw:
            return None
        z = raw.find(b'\0')
        if z >= 0:
            raw = raw[:z]
        if len(raw) < 2:
            return None
        try:
            s = raw.decode('ascii')
        except UnicodeDecodeError:
            return None
        if all(32 <= ord(c) < 127 for c in s):
            return s
        return None

    def func_bounds(self, rva: int):
        i = bisect.bisect_right(self.func_starts, rva) - 1
        if i >= 0:
            a, b = self.funcs[i]
            if a <= rva < b:
                return a, b
        return None


def build_registration_tables(pe: PE64, target_add_rva: int):
    """Scan .text for all calls/tail-jumps to Function_Add or Variable_BuiltIn_Add."""
    _, tva, _, troff, trsize = pe.sec_by_name['.text']
    code = pe.mm[troff:troff + trsize]
    entries = {}
    init_funcs = {}

    for opcode in (0xE8, 0xE9):
        needle = bytes([opcode])
        pos = 0
        while True:
            idx = code.find(needle, pos)
            if idx < 0 or idx + 5 > len(code):
                break
            disp = struct.unpack_from('<i', code, idx + 1)[0]
            if tva + idx + 5 + disp == target_add_rva:
                call_rva = tva + idx
                fb = pe.func_bounds(call_rva)
                if fb:
                    init_funcs[fb[0]] = init_funcs.get(fb[0], 0) + 1
                    # Decode lea rcx, [rip+disp32] (48 8d 0d) and lea rdx, [rip+disp32] (48 8d 15)
                    # strictly after the previous call so adjacent calls never bleed.
                    win_start = max(fb[0], call_rva - 40)
                    win = pe.read_rva(win_start, call_rva - win_start) or b''
                    name = None
                    fn_rva = None
                    for i in range(len(win) - 6):
                        if win[i] == 0xE8 and i + 5 <= len(win):
                            relc = struct.unpack_from('<i', win, i + 1)[0]
                            if win_start + i + 5 + relc == target_add_rva:
                                name = None
                                fn_rva = None
                                continue
                        if win[i] == 0x48 and win[i + 1] == 0x8D:
                            modrm = win[i + 2]
                            if modrm in (0x0D, 0x15):
                                rel = struct.unpack_from('<i', win, i + 3)[0]
                                tgt = win_start + i + 7 + rel
                                if modrm == 0x0D:
                                    s = pe.cstr_rva(tgt)
                                    if s:
                                        name = s
                                elif modrm == 0x15:
                                    if pe.section_of(tgt) == '.text':
                                        fn_rva = tgt
                    if name and fn_rva:
                        entries[fn_rva] = name
            pos = idx + 1
    return entries, init_funcs


def find_gml_symbol_in_func(pe: PE64, func_rva: int):
    """Find gml_Script_* / gml_Object_* referenced via lea rax, [rip+disp32] in function."""
    fb = pe.func_bounds(func_rva)
    if not fb:
        return None
    scan_len = min(fb[1] - fb[0], 0x200)
    raw = pe.read_rva(fb[0], scan_len) or b''
    for i in range(len(raw) - 6):
        if raw[i] == 0x48 and raw[i + 1] == 0x8D and (raw[i + 2] & 0xC7) == 0x05:
            rel = struct.unpack_from('<i', raw, i + 3)[0]
            tgt = fb[0] + i + 7 + rel
            s = pe.cstr_rva(tgt)
            if s and (s.startswith('gml_Script_') or s.startswith('gml_Object_')):
                return s
    return None


def strip_c_comments(text: str) -> str:
    text = re.sub(r'/\*.*?\*/', ' ', text, flags=re.S)
    text = re.sub(r'//[^\n]*', ' ', text)
    return text


def parse_byte_arrays(clean_src: str):
    arrays = {}
    pat = re.compile(r'const\s+BYTE\s+(\w+)\s*\[\s*\]\s*=\s*\{([^}]+)\}')
    for m in pat.finditer(clean_src):
        name = m.group(1)
        items = [x.strip() for x in m.group(2).split(',') if x.strip()]
        vals = bytes(int(x, 0) & 0xFF for x in items)
        arrays[name] = vals
    return arrays


def verify_bridge(exe_path: Path, bridge_dir: Path) -> int:
    pe = PE64(exe_path)
    errors = []
    verified_count = 0
    try:
        if pe.machine != EXPECTED_MACHINE:
            errors.append(f'PE machine mismatch: 0x{pe.machine:x} != 0x{EXPECTED_MACHINE:x}')
        if pe.size_of_image != EXPECTED_SIZE_OF_IMAGE:
            errors.append(f'PE SizeOfImage mismatch: 0x{pe.size_of_image:x} != 0x{EXPECTED_SIZE_OF_IMAGE:x}')

        builtins, init_funcs = build_registration_tables(pe, FUNCTION_ADD_RVA)
        builtin_vars, var_init_funcs = build_registration_tables(pe, BUILTIN_VAR_ADD_RVA)
        all_init_funcs = dict(init_funcs)
        for k, v in var_init_funcs.items():
            all_init_funcs[k] = all_init_funcs.get(k, 0) + v
        print(
            f'Indexed {len(builtins)} GameMaker builtins ({len(init_funcs)} Function_Add initializers) '
            f'and {len(builtin_vars)} builtin variable getters ({len(var_init_funcs)} initializers).'
        )
        if len(builtins) < 1500:
            errors.append(f'Builtin extraction unexpectedly small ({len(builtins)}); check FUNCTION_ADD_RVA.')
        if CATASTROPHIC_REGRESSION_RVA not in init_funcs:
            errors.append(f'Self-check failed: 0x{CATASTROPHIC_REGRESSION_RVA:x} not detected in Function_Add initializers!')
        else:
            print(f'Self-check OK: 0x{CATASTROPHIC_REGRESSION_RVA:x} flagged as Function_Add initializer ({init_funcs[CATASTROPHIC_REGRESSION_RVA]} calls).')

        files = sorted(list(bridge_dir.glob('*.c')) + list(bridge_dir.glob('*.h')))
        if not files:
            errors.append(f'No C/H files found in {bridge_dir}')
            return 1

        # Collect all byte arrays across files for prologue verification
        all_arrays = {}
        file_texts = {}
        for f in files:
            clean = strip_c_comments(f.read_text(encoding='utf-8'))
            file_texts[f.name] = clean
            for k, v in parse_byte_arrays(clean).items():
                all_arrays[(f.name, k)] = v

        # 1. Global safety sweep: NO hex literal anywhere in native/Bridge may match a Function_Add/Var_Add initializer
        for fname, clean in file_texts.items():
            for m in re.finditer(r'0x([0-9a-fA-F]{5,8})\b', clean):
                val = int(m.group(1), 16)
                fb = pe.func_bounds(val)
                if fb and fb[0] in all_init_funcs:
                    errors.append(
                        f'{fname}: FORBIDDEN RVA 0x{val:x} lies inside registration initializer '
                        f'0x{fb[0]:x} ({all_init_funcs[fb[0]]} registration calls)!'
                    )

        # 2. Verify all call_builtin / call_instance_builtin / ((Builtin)(game+...))
        builtin_calls = []
        for fname, clean in file_texts.items():
            for m in re.finditer(r'(?:call_builtin|call_instance_builtin)\s*\(\s*0x([0-9a-fA-F]+)', clean):
                builtin_calls.append((fname, int(m.group(1), 16)))
            for m in re.finditer(r'\(\s*Builtin\s*\)\s*\(\s*game\s*\+\s*0x([0-9a-fA-F]+)', clean):
                builtin_calls.append((fname, int(m.group(1), 16)))

        seen_builtins = set()
        for fname, rva in builtin_calls:
            fb = pe.func_bounds(rva)
            if pe.section_of(rva) != '.text':
                errors.append(f'{fname}: builtin RVA 0x{rva:x} is not in .text!')
            elif fb and fb[0] != rva:
                errors.append(f'{fname}: builtin RVA 0x{rva:x} lands mid-function inside 0x{fb[0]:x}..0x{fb[1]:x}!')
            elif rva not in builtins:
                errors.append(f'{fname}: builtin RVA 0x{rva:x} is NOT registered via Function_Add!')
            else:
                verified_count += 1
                if rva not in seen_builtins:
                    seen_builtins.add(rva)
                    print(f'  [BUILTIN] 0x{rva:x} -> {builtins[rva]} ({fname})')

        # 3. Verify all call_script / ((GameScript)(game+...)) / ((ObjectEvent)(game+...))
        script_calls = []
        for fname, clean in file_texts.items():
            for m in re.finditer(r'call_script\s*\(\s*0x([0-9a-fA-F]+)', clean):
                script_calls.append((fname, int(m.group(1), 16)))
            for m in re.finditer(r'\(\s*(?:GameScript|ObjectEvent)\s*\)\s*\(\s*game\s*\+\s*0x([0-9a-fA-F]+)', clean):
                script_calls.append((fname, int(m.group(1), 16)))

        seen_scripts = set()
        for fname, rva in script_calls:
            if rva not in pe.func_start_set:
                errors.append(f'{fname}: script/event RVA 0x{rva:x} is not a .pdata function start!')
                continue
            sym = find_gml_symbol_in_func(pe, rva)
            if not sym:
                errors.append(f'{fname}: script/event RVA 0x{rva:x} has no gml_Script_/gml_Object_ symbol reference!')
            else:
                verified_count += 1
                if rva not in seen_scripts:
                    seen_scripts.add(rva)
                    print(f'  [SCRIPT ] 0x{rva:x} -> {sym} ({fname})')

        # 4. Verify builtin_var(...) getters against Variable_BuiltIn_Add registration table
        seen_vars = set()
        for fname, clean in file_texts.items():
            for m in re.finditer(r'builtin_var\s*\(\s*0x([0-9a-fA-F]+)', clean):
                rva = int(m.group(1), 16)
                if rva not in builtin_vars:
                    errors.append(f'{fname}: builtin_var RVA 0x{rva:x} is NOT registered via Variable_BuiltIn_Add!')
                else:
                    verified_count += 1
                    if rva not in seen_vars:
                        seen_vars.add(rva)
                        print(f'  [VARGET ] 0x{rva:x} -> {builtin_vars[rva]} ({fname})')

        # 5. Verify direct game+0x... references (helpers in .text, globals in .data)
        seen_direct = set()
        for fname, clean in file_texts.items():
            for m in re.finditer(r'game\s*\+\s*0x([0-9a-fA-F]+)', clean):
                rva = int(m.group(1), 16)
                sec = pe.section_of(rva)
                if sec == '.text':
                    if rva not in pe.func_start_set:
                        errors.append(f'{fname}: game+0x{rva:x} in .text is not a .pdata function start!')
                    else:
                        verified_count += 1
                        if rva not in seen_direct:
                            seen_direct.add(rva)
                            label = builtins.get(rva) or find_gml_symbol_in_func(pe, rva) or 'runtime_helper'
                            print(f'  [TEXT   ] 0x{rva:x} -> {label} ({fname})')
                elif sec == '.data':
                    verified_count += 1
                    if rva not in seen_direct:
                        seen_direct.add(rva)
                        print(f'  [DATA   ] 0x{rva:x} ({fname})')
                else:
                    errors.append(f'{fname}: game+0x{rva:x} points to unexpected section {sec!r}!')

        # 6. Verify all prologue byte guards: memcmp(game+0x..., arr, sizeof(arr))
        for fname, clean in file_texts.items():
            for m in re.finditer(r'memcmp\s*\(\s*game\s*\+\s*0x([0-9a-fA-F]+)\s*,\s*(\w+)\s*,\s*sizeof\s*\(\s*\2\s*\)\s*\)', clean):
                rva = int(m.group(1), 16)
                arr_name = m.group(2)
                expected = all_arrays.get((fname, arr_name))
                if expected is None:
                    errors.append(f'{fname}: could not locate byte array {arr_name} for memcmp @ 0x{rva:x}')
                    continue
                actual = pe.read_rva(rva, len(expected))
                if actual != expected:
                    errors.append(
                        f'{fname}: prologue mismatch at 0x{rva:x} ({arr_name}): '
                        f'expected {expected.hex(" ")}, got {actual.hex(" ") if actual else "NONE"}'
                    )
                else:
                    verified_count += 1
                    print(f'  [PROLOG ] 0x{rva:x} ({arr_name}, {len(expected)}B) MATCH ({fname})')

        # 7. Verify highlight.h hook prologue & direct E8 call sites
        hl = file_texts.get('highlight.h', '')
        if hl:
            entry_m = re.search(r'entry\s*=\s*game\s*\+\s*0x([0-9a-fA-F]+)', hl)
            sites_m = re.search(r'sites\s*\[\s*\]\s*=\s*\{([^}]+)\}', hl)
            expected_hl = all_arrays.get(('highlight.h', 'expected'))
            if entry_m and expected_hl:
                entry_rva = int(entry_m.group(1), 16)
                actual = pe.read_rva(entry_rva, len(expected_hl))
                if actual != expected_hl:
                    errors.append(f'highlight.h: entry 0x{entry_rva:x} prologue mismatch!')
                else:
                    sym = find_gml_symbol_in_func(pe, entry_rva)
                    verified_count += 1
                    print(f'  [HOOK   ] 0x{entry_rva:x} -> {sym} ({len(expected_hl)}B) MATCH (highlight.h)')
                if sites_m:
                    site_rvas = [int(x.strip(), 0) for x in sites_m.group(1).split(',') if x.strip()]
                    ret_rvas = [int(x, 16) for x in re.findall(r'caller\s*==\s*0x([0-9a-fA-F]+)', hl)]
                    for srva in site_rvas:
                        raw5 = pe.read_rva(srva, 5)
                        if not raw5 or raw5[0] != 0xE8:
                            errors.append(f'highlight.h: site 0x{srva:x} is not an E8 CALL instruction!')
                            continue
                        rel = struct.unpack_from('<i', raw5, 1)[0]
                        if srva + 5 + rel != entry_rva:
                            errors.append(f'highlight.h: site 0x{srva:x} calls 0x{srva + 5 + rel:x}, expected 0x{entry_rva:x}!')
                        elif (srva + 5) not in ret_rvas:
                            errors.append(f'highlight.h: return address 0x{srva + 5:x} missing from label_query_site!')
                        else:
                            verified_count += 1
                            print(f'  [SITE   ] 0x{srva:x} -> CALL 0x{entry_rva:x} (ret 0x{srva+5:x}) MATCH (highlight.h)')
                    for rrva in ret_rvas:
                        if (rrva - 5) not in site_rvas:
                            errors.append(f'highlight.h: label_query_site 0x{rrva:x} has no matching guarded call site!')
    finally:
        pe.close()

    if errors:
        print('\nRVA VERIFICATION FAILED:', file=sys.stderr)
        for e in errors:
            print(f'  ERROR: {e}', file=sys.stderr)
        return 1
    print(f'\nALL {verified_count} bridge RVA/prologue/site checks PASSED with 0 errors.')
    return 0


def main():
    ap = argparse.ArgumentParser(description='Verify all native/Bridge RVAs against StoneShard.exe')
    ap.add_argument('--exe', type=Path, help='Optional direct path to StoneShard.exe (defaults to STONESHARD_DIR)')
    args = ap.parse_args()
    exe_path = args.exe.resolve() if args.exe else (game_directory() / 'StoneShard.exe')
    if not exe_path.is_file():
        raise SystemExit(f'StoneShard.exe not found at {exe_path}')
    repo_root = Path(__file__).resolve().parent.parent
    bridge_dir = repo_root / 'native' / 'Bridge'
    sys.exit(verify_bridge(exe_path, bridge_dir))


if __name__ == '__main__':
    main()

"""Create, synchronize and check UI translations using only Python's standard library."""
import argparse
import json
import re
import sys
from html.parser import HTMLParser
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / 'src/App'
LOCALES = APP / 'locales'
UI = [APP / 'wwwroot', ROOT / 'office-sim']
CALL = re.compile(r'\b(?:I18n\.T|L|officeText)\(("(?:[^"\\]|\\.)*")')
SLOTS = re.compile(r'\{\d+\}')


class Markup(HTMLParser):
    def __init__(self, keys):
        super().__init__()
        self.keys = keys
        self.skip = False

    def handle_starttag(self, tag, attrs):
        self.skip = tag in ('style', 'script')
        for name, value in attrs:
            if name in ('title', 'alt', 'aria-label', 'placeholder', 'data-tip') and value:
                self.keys.add(value)

    def handle_endtag(self, tag):
        self.skip = False

    def handle_data(self, text):
        if not self.skip and text.strip() and text.strip() != 'Multi-Agent Orchestrator':
            self.keys.add(text.strip())


def sources():
    keys, ui_keys = set(), set()
    files = [f for f in (ROOT / 'src').rglob('*.cs') if not {'bin', 'obj'}.intersection(f.parts)]
    for folder in UI:
        files.extend(folder.glob('*.js'))
        Markup(ui_keys).feed((folder / 'index.html').read_text('utf-8-sig'))
    for path in files:
        for line_no, line in enumerate(path.read_text('utf-8-sig').splitlines(), 1):
            target = ui_keys if path.suffix == ".js" else keys
            target.update(json.loads(m) for m in CALL.findall(line))
            raw = CALL.sub('', line).strip()
            if raw.startswith(('//', '/*', '*', '[GeneratedRegex', 'const FONT =')):
                continue
            # Catch new Turkish literals outside the translation helpers.
            for literal in re.findall(r"""['"`]([^'"`\n]{2,})['"`]""", raw):
                if re.search('[çğıöşüÇĞİÖŞÜ]', literal) and literal not in ('Türkçe', 'İ', 'ı'):
                    report(f'{path.name}:{line_no} raw text: {literal}')
    return keys | ui_keys, ui_keys


def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f'Duplicate key: {key}')
        result[key] = value
    return result


errors = []


def report(message):
    errors.append(message)


def write(path, name, messages):
    data = {'name': name, 'messages': messages}
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    options = parser.add_mutually_exclusive_group()
    options.add_argument('--add', nargs=2, metavar=('CODE', 'NAME'))
    options.add_argument('--sync', action='store_true', help='Append missing keys, keeping existing translations')
    args = parser.parse_args()
    keys, ui_keys = sources()
    if args.add:
        code, name = args.add
        if not re.fullmatch(r'[a-z]{2,3}(?:-[A-Za-z0-9]{2,8})*', code) or not name.strip():
            parser.error('Use a language tag and a native name, e.g. it Italiano')
        path = LOCALES / (code + '.json')
        if path.exists():
            parser.error(f'{path.name} already exists')
        write(path, name, dict.fromkeys(sorted(keys), ''))
        print(path)
        return
    packs = sorted(LOCALES.glob('*.json'))
    if not (LOCALES / 'tr.json').exists():
        parser.error('Missing tr.json')
    for path in packs:
        data = json.loads(path.read_text('utf-8-sig'), object_pairs_hook=unique)
        messages = data['messages']
        if not data['name'].strip():
            report(f'{path.name} missing language name')
        if args.sync:
            for k in sorted(keys - messages.keys()):
                messages[k] = k if path.stem == 'tr' else ''
            write(path, data['name'], messages)
        for k in sorted(keys | messages.keys()):
            v = messages.get(k)
            if k not in keys:
                report(f'{path.name} unused: {k}')
            elif not isinstance(v, str) or not v.strip():
                report(f'{path.name} missing: {k}')
            elif sorted(SLOTS.findall(k)) != sorted(SLOTS.findall(v)) or re.search('[{}]', SLOTS.sub('', v)):
                report(f'{path.name} placeholders: {k}')
            elif k in ui_keys and ('<' in v or '"' in v):
                report(f'{path.name} use plain text and typographic quotes: {k}')
            elif path.stem == 'tr' and k != v:
                report(f'{path.name} source mismatch: {k}')
    for error in errors:
        print(error, file=sys.stderr)
    print(f'{len(packs)} languages, {len(keys)} messages, {len(errors)} errors')
    sys.exit(bool(errors))


if __name__ == '__main__':
    main()

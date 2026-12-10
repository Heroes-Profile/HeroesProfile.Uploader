"""
Machine-translates the uploader's text into Heroesprofile.Uploader.Desktop/Localization/Lang/{code}.json - the
uploader's copy of heroesprofile.com's `php artisan translations:strings`.

The text to translate is found in the code: T("...") and N("...") in the C# (Desktop and Common), and
{gui:T '...'} in the .axaml layouts. Only text without a translation yet is sent, existing translations are never
changed (so hand corrections stay), and text no longer in the code is dropped from the files.

    pip install anthropic
    python tools/translate.py                 # every language
    python tools/translate.py de fr           # just these
    python tools/translate.py --dry-run       # list what's missing, send nothing
    python tools/translate.py --check         # fail on missing, stale or broken translations (CI)
    python tools/translate.py --site ../heroesprofile   # also hand Claude the site's own wording of the same text

Needs an API key in ANTHROPIC_API_KEY (or HEROESPROFILE_TRANSLATIONS_ANTHROPIC_API_KEY, the site's name for it).
"""

import argparse
import html
import json
import os
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
LANG_DIR = ROOT / "Heroesprofile.Uploader.Desktop" / "Localization" / "Lang"
SOURCE_DIRS = [ROOT / "Heroesprofile.Uploader.Desktop", ROOT / "Heroesprofile.Uploader.Common"]

# heroesprofile.com's languages (config/app.php supported_locales), as Localization/Languages.cs lists them
LANGUAGES = {
    "de": "German",
    "es": "Spanish (Spain)",
    "es-MX": "Spanish (Latin America)",
    "fr": "French",
    "it": "Italian",
    "ko": "Korean",
    "pl": "Polish",
    "pt-BR": "Portuguese (Brazil)",
    "ru": "Russian",
    "zh-CN": "Simplified Chinese",
    "zh-TW": "Traditional Chinese (Taiwan)",
}

MODEL = "claude-opus-5-5"
BATCH = 60

CS_CALL = re.compile(r'(?<![\w$@"])(?:Loc\.)?[TN]\(\s*"((?:[^"\\\n]|\\.)*)"')
AXAML_CALL = re.compile(r"\{gui:T\s+'((?:[^'\\]|\\.)*)'\}")
XML_COMMENT = re.compile(r"<!--.*?-->", re.S)
PLACEHOLDER = re.compile(r"\{\d+\}")

CS_ESCAPES = {'"': '"', "\\": "\\", "n": "\n", "t": "\t", "r": "\r", "'": "'", "0": "\0"}


def unescape_cs(text):
    return re.sub(r"\\(.)", lambda m: CS_ESCAPES.get(m.group(1), m.group(0)), text)


def unescape_axaml(text):
    # The markup extension's own escapes, then the XML entities (&amp;, &#x0a;) the parser decodes before it
    return html.unescape(re.sub(r"\\(.)", r"\1", text))


def find_strings():
    """Every text the uploader shows, in English, in the order first found, with where: (file, line)."""
    found = {}
    for source_dir in SOURCE_DIRS:
        for path in sorted(source_dir.rglob("*")):
            if path.suffix not in (".cs", ".axaml") or any(part in ("bin", "obj") for part in path.relative_to(source_dir).parts):
                continue
            source = path.read_text(encoding="utf-8-sig")
            if path.suffix == ".cs":
                # Comment lines blanked, so an example in a doc comment isn't taken for text to show (and the
                # line numbers stay right)
                text = "\n".join("" if line.lstrip().startswith("//") else line for line in source.splitlines())
                pattern, unescape = CS_CALL, unescape_cs
            elif path.suffix == ".axaml":
                # Comments blanked to their own line breaks, for the same reasons
                text = XML_COMMENT.sub(lambda m: "\n" * m.group(0).count("\n"), source)
                pattern, unescape = AXAML_CALL, unescape_axaml
            else:
                continue
            for match in pattern.finditer(text):
                english = unescape(match.group(1))
                if english.strip():
                    line = text.count("\n", 0, match.start()) + 1
                    found.setdefault(english, (path.relative_to(ROOT).as_posix(), line))
    return found


def check(strings, codes):
    """
    What --check fails on, per language: text in the code with no translation, translations of text the code no
    longer has, empty translations, and translations that don't keep the English's {0} placeholders. Printed, and
    in GitHub Actions also as annotations on the files and a summary on the run.
    """
    in_actions = os.environ.get("GITHUB_ACTIONS") == "true"
    problems = []  # (file, line or None, message)
    for code in codes:
        existing = load(code)
        lang_file = (LANG_DIR / f"{code}.json").relative_to(ROOT).as_posix()
        for english, (path, line) in strings.items():
            if english not in existing:
                problems.append((path, line, f"No {code} translation for {english!r}"))
        for english, translated in existing.items():
            if english not in strings:
                problems.append((lang_file, None, f"{code}: {english!r} is no longer in the code"))
            elif not translated.strip():
                problems.append((lang_file, None, f"{code}: the translation of {english!r} is empty"))
            elif sorted(PLACEHOLDER.findall(english)) != sorted(PLACEHOLDER.findall(translated)):
                problems.append((lang_file, None, f"{code}: {translated!r} doesn't keep the placeholders of {english!r}"))

    for path, line, message in problems:
        print(f"{path}{f':{line}' if line else ''}: {message}")
        if in_actions:
            where = f"file={path}" + (f",line={line}" if line else "")
            # Annotation text can't hold raw line breaks
            print(f"::error {where}::{message.replace('%', '%25').replace(chr(13), '%0D').replace(chr(10), '%0A')}")

    fix = ("Run `python tools/translate.py` (needs `pip install anthropic` and an API key) to translate new text and "
           "drop text no longer used, or edit Heroesprofile.Uploader.Desktop/Localization/Lang/{code}.json by hand.")
    if problems:
        print(f"\n{len(problems)} problem(s). {fix}")
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if in_actions and summary:
        with open(summary, "a", encoding="utf-8") as out:
            if problems:
                out.write(f"### Translations: {len(problems)} problem(s)\n\n")
                for path, line, message in problems[:200]:
                    out.write(f"- `{path}{f':{line}' if line else ''}` {message}\n")
                out.write(f"\n{fix}\n")
            else:
                out.write(f"### Translations: all {len(strings)} texts translated into {len(codes)} languages\n")
    return not problems


def load(code):
    path = LANG_DIR / f"{code}.json"
    return json.loads(path.read_text(encoding="utf-8")) if path.exists() else {}


def save(code, strings):
    LANG_DIR.mkdir(parents=True, exist_ok=True)
    text = json.dumps(dict(sorted(strings.items())), ensure_ascii=False, indent=4)
    (LANG_DIR / f"{code}.json").write_text(text + "\n", encoding="utf-8", newline="\n")


def site_wording(site, code, english_list):
    """The site's own translation of any of the same text, so the two say it alike."""
    if not site:
        return {}
    path = Path(site) / "lang" / f"{code}.json"
    if not path.exists():
        return {}
    strings = json.loads(path.read_text(encoding="utf-8"))
    return {e: strings[e] for e in english_list if strings.get(e)}


SYSTEM = """You translate the interface of the Heroes Profile Uploader, a small desktop app (Windows, macOS and Linux) \
that uploads Heroes of the Storm replay files to heroesprofile.com, a stats site for the game. It can open a pre-match \
page when a game loads and a post-match page after it, feed a Twitch extension, call a webhook, and read Storm League \
ranks from the loading screen.

Translate each text into {language} as a native app would word it: short and plain, because it sits on buttons, \
checkboxes, menu items, status lines and small hint text with little room. Rules:
- Keep placeholders such as {{0}} and {{1}} exactly, once each.
- Keep these as they are: Heroes Profile, heroesprofile.com and its paths, Heroes of the Storm, Battle.net, Twitch, \
Discord, Slack, GitHub, Wine, Proton, Steam, X11, XWayland, Tesseract, tesseract-ocr package names, drive_c, \
compatdata/<appid>, file and folder names in quotes such as "Accounts", urls, email addresses, HTTP POST, json, \
and the json field names 'content', 'text', 'event' and 'url'.
- Game terms (Storm League, Brawl, AI, PTR, replay) as Blizzard's own {language} version of Heroes of the Storm says them.
- Windows, macOS and Linux settings and menu names (Settings → Apps, System Settings, Privacy & Security, Screen \
Recording, Task Manager, tray, menu bar) as those systems name them in {language}.
- Keep the English text's line breaks, trailing punctuation, "..." and "…".
- When a text is a label that names something the user clicks elsewhere (for example "Open Settings" when the button \
is "Settings"), use the same word as your translation of that thing."""


def translate(client, code, items, site):
    """Translations for items ({id: english}), as {id: translated}; any that break a placeholder are left out."""
    import anthropic

    language = LANGUAGES[code]
    glossary = site_wording(site, code, list(items.values()))
    prompt = "Translate each text. Answer with every id.\n\n" + json.dumps(
        [{"id": i, "text": english} for i, english in items.items()], ensure_ascii=False, indent=1)
    if glossary:
        prompt += "\n\nheroesprofile.com already translates some of the same text like this; use the same wording:\n" + \
            json.dumps(glossary, ensure_ascii=False, indent=1)

    schema = {
        "type": "object",
        "properties": {
            "translations": {
                "type": "array",
                "items": {
                    "type": "object",
                    "properties": {"id": {"type": "integer"}, "text": {"type": "string"}},
                    "required": ["id", "text"],
                    "additionalProperties": False,
                },
            },
        },
        "required": ["translations"],
        "additionalProperties": False,
    }

    with client.beta.messages.stream(
        model=MODEL,
        max_tokens=64000,
        # Rerun on another model by Anthropic's own routing if this one declines
        betas=["server-side-fallback-2026-07-01"],
        fallbacks="default",
        output_config={"effort": "high", "format": {"type": "json_schema", "schema": schema}},
        system=SYSTEM.format(language=language),
        messages=[{"role": "user", "content": prompt}],
    ) as stream:
        response = stream.get_final_message()

    if response.stop_reason == "refusal":
        print(f"  {code}: declined, try again later", file=sys.stderr)
        return {}
    if response.stop_reason == "max_tokens":
        print(f"  {code}: answer cut off, try again with fewer at a time", file=sys.stderr)
        return {}

    text = "".join(block.text for block in response.content if block.type == "text")
    result = {}
    for entry in json.loads(text)["translations"]:
        english = items.get(entry["id"])
        translated = entry["text"]
        if english is None or not translated.strip():
            continue
        if sorted(PLACEHOLDER.findall(english)) != sorted(PLACEHOLDER.findall(translated)):
            print(f"  {code}: placeholders changed, skipped: {english!r} -> {translated!r}", file=sys.stderr)
            continue
        result[entry["id"]] = translated
    _ = anthropic  # imported here so --check and --dry-run work without the package
    return result


def main():
    parser = argparse.ArgumentParser(description="Machine-translate missing uploader text into Localization/Lang/{code}.json")
    parser.add_argument("locale", nargs="*", help="languages to fill (default: all)")
    parser.add_argument("--dry-run", action="store_true", help="only list what is missing")
    parser.add_argument("--check", action="store_true", help="fail on missing, no longer used, empty or placeholder-breaking translations (CI)")
    parser.add_argument("--site", help="the heroesprofile website repository, for its wording of the same text")
    args = parser.parse_args()
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stderr.reconfigure(encoding="utf-8")

    codes = args.locale or list(LANGUAGES)
    for code in codes:
        if code not in LANGUAGES:
            parser.error(f"unsupported language: {code} (one of {', '.join(LANGUAGES)})")

    strings = find_strings()
    print(f"{len(strings)} texts in the code")

    if args.check:
        sys.exit(0 if check(strings, codes) else 1)

    client = None
    for code in codes:
        existing = load(code)
        kept = {english: text for english, text in existing.items() if english in strings}
        missing = [english for english in strings if english not in kept]
        dropped = len(existing) - len(kept)
        print(f"{code}: {len(missing)} missing" + (f", {dropped} no longer used" if dropped else ""))
        if args.dry_run:
            for english in missing:
                path, line = strings[english]
                print(f"  {english!r}  ({path}:{line})")
            continue

        if missing and client is None:
            import anthropic
            key = os.environ.get("ANTHROPIC_API_KEY") or os.environ.get("HEROESPROFILE_TRANSLATIONS_ANTHROPIC_API_KEY")
            client = anthropic.Anthropic(api_key=key) if key else anthropic.Anthropic()

        for start in range(0, len(missing), BATCH):
            batch = {i: english for i, english in enumerate(missing[start:start + BATCH])}
            for i, translated in translate(client, code, batch, args.site).items():
                kept[batch[i]] = translated
            save(code, kept)
        if not missing and dropped:
            save(code, kept)

        still = [english for english in strings if english not in kept]
        if still:
            print(f"  {code}: {len(still)} still missing - run again")


if __name__ == "__main__":
    main()

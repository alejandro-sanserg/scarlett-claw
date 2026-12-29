"""Keeps this Claw version of Scarlett on the newest Scarlett. Run by .github/workflows/claw-update.yml.

  claw.py pick    which Scarlett release to take in, and the number of our next release
  claw.py merge   puts our changes on top of that release, as one commit
  claw.py guard   checks the merged result: hardware limits, update address, nothing left half merged
  claw.py stamp   writes our version number into both manifests, only for packing

Python's standard library and git, nothing else.
"""
import argparse
import json
import os
import re
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
STATE = 'scripts/claw/upstream.json'
# These are ours alone: Scarlett's own release jobs must not run here, and its changes never touch the update setup.
OURS_ALONE = ('.github', 'scripts/claw')
TEXTS = re.compile(r'^Scarlett/Strings/[^/]+/Resources\.resw$')
# What the firmware is told, and in which bounds.
HARDWARE = ('Scarlett/Services/Power/ClawScripts.cs', 'Scarlett/Services/Power/ClawModel.cs',
            'Scarlett/Services/Devices/Claw/ClawFirmwareRules.cs')
ENTRY = re.compile(r'[ \t]*<data name="([^"]+)".*?</data>[ \t]*\n', re.S)


def git(*args, data=None, env=None, ok=(0,)):
    run = subprocess.run(['git', *args], cwd=ROOT, input=data, capture_output=True, env={**os.environ, **(env or {})})
    if run.returncode not in ok:
        raise SystemExit(f'git {" ".join(args[:3])} failed: {run.stderr.decode("utf-8", "replace")}')
    return run.stdout


def text(*args, **kw):
    return git(*args, **kw).decode('utf-8', 'surrogateescape').strip()


def blob(tree, path):
    """A file's bytes in a commit or tree, or None."""
    run = subprocess.run(['git', 'cat-file', 'blob', f'{tree}:{path}'], cwd=ROOT, capture_output=True)
    return run.stdout if run.returncode == 0 else None


def output(**values):
    """Prints values and hands them to the workflow's next steps."""
    lines = ''.join(f'{k}={str(v).lower() if isinstance(v, bool) else v}\n' for k, v in values.items())
    print(lines, end='')
    if os.environ.get('GITHUB_OUTPUT'):
        with open(os.environ['GITHUB_OUTPUT'], 'a', encoding='utf-8') as f:
            f.write(lines)


# ── Which version ───────────────────────────────────────────────────────────

def parts(tag):
    """'v0.2.9.2' as (0, 2, 9, 2), 'v0.2.10' as (0, 2, 10, 0); None for anything else."""
    m = re.fullmatch(r'v(\d+)\.(\d+)\.(\d+)(?:\.(\d+))?', tag or '')
    return tuple(int(n or 0) for n in m.groups()) if m else None


def newest_stable(releases):
    """The highest finished release: no drafts, no experimental builds."""
    found = [r['tag_name'] for r in releases if not r['draft'] and not r['prerelease'] and parts(r['tag_name'])]
    return max(found, key=parts, default=None)


def next_version(upstream, taken):
    """
    Our release's number for an upstream tag. The app compares numbers, and a repair of ours must be higher than what
    it repairs, yet lower than Scarlett's next version. So Scarlett's fourth part counts in hundreds, our repairs in ones:
    v0.2.10 gives 0.2.10, then 0.2.10.1; v0.2.9.2 gives 0.2.9.200, then 0.2.9.201.
    """
    a, b, c, d = parts(upstream)
    used = {parts(t) for t in taken}
    for repair in range(100):
        if (a, b, c, d * 100 + repair) not in used:
            fourth = d * 100 + repair
            return f'{a}.{b}.{c}' + (f'.{fourth}' if fourth else '')
    raise SystemExit('100 repairs of one version: something is wrong')


def pick(args):
    state = json.loads(blob('HEAD', STATE))
    with open(args.releases, encoding='utf-8') as f:
        newest = newest_stable(json.load(f))
    with open(args.own_releases, encoding='utf-8') as f:
        own = [r['tag_name'] for r in json.load(f) if parts(r['tag_name'])]
    merge = bool(newest) and parts(newest) > parts(state['tag'])
    target = newest if merge else state['tag']
    # Something of ours that isn't out yet, such as a repair pushed by hand. The update setup itself is no reason.
    last = max(own, key=parts, default=None)
    unreleased = last is None or bool(text('diff', '--name-only', last, 'HEAD', '--', '.', *(f':(exclude){p}' for p in OURS_ALONE)))
    output(merge=merge, work=merge or unreleased, upstream=target, version=next_version(target, own))


# ── Merging ─────────────────────────────────────────────────────────────────

def merge_texts(base, ours, theirs):
    """
    A language file: Scarlett's new one, with our entries added and our changed ones changed. Both sides add lines at the
    end, where git sees a conflict each time and there is none. Returns the file and the entries both sides changed.
    """
    def entries(data):
        return {m.group(1): m.group(0) for m in ENTRY.finditer(data)}
    b, o, t = entries(base), entries(ours), entries(theirs)
    result, added, clashes = theirs, [], []
    for name, block in o.items():
        if b.get(name) == block or t.get(name) == block:
            continue
        if name not in b and name not in t:
            added.append(block)
        elif name in b and name not in t:
            continue  # Scarlett dropped the text we had reworded: it is used nowhere any more.
        elif t[name] == b.get(name):
            result = result.replace(t[name], block, 1)
        else:
            clashes.append((name, block.strip(), t[name].strip()))
    for name in b.keys() - o.keys():
        if t.get(name) == b[name]:
            result = result.replace(t[name], '', 1)
    end = result.rindex('</root>')
    return result[:end] + ''.join(added) + result[end:], clashes


def merge(args):
    state = json.loads(blob('HEAD', STATE))
    theirs = text('rev-parse', f'{args.commit}^{{commit}}')
    base = state['commit']
    out = git('merge-tree', '--write-tree', '--name-only', '--no-messages', '-z', f'--merge-base={base}', 'HEAD', theirs, ok=(0, 1))
    tree, *conflicts = [p.decode('utf-8', 'surrogateescape') for p in out.split(b'\0') if p]
    open_files = [p for p in conflicts if not TEXTS.match(p) and not p.startswith(tuple(f'{d}/' for d in OURS_ALONE))]
    notes = [f'- {p}: git left conflict markers' for p in open_files]

    with tempfile.TemporaryDirectory() as folder:
        env = {'GIT_INDEX_FILE': os.path.join(folder, 'index')}
        git('read-tree', tree, env=env)

        def put(path, data):
            sha = git('hash-object', '-w', '--stdin', data=data).decode().strip()
            git('update-index', '--add', '--cacheinfo', f'100644,{sha},{path}', env=env)

        for path in text('ls-tree', '-r', '--name-only', theirs, 'Scarlett/Strings').split('\n'):
            sides = [blob(c, path) for c in (base, 'HEAD', theirs)]
            if not TEXTS.match(path) or sides[1] is None or sides[0] is None:
                continue  # A new language: the translation check then says which of our texts it lacks.
            merged, clashes = merge_texts(*(s.decode('utf-8') for s in sides))
            put(path, merged.encode('utf-8'))
            notes += [f'- {path}, text {n}: both changed it. Scarlett\'s is in the file now.\n  Ours was: {o}' for n, o, _ in clashes]

        for folder_path in OURS_ALONE:
            present = text('ls-files', '-z', '--', folder_path, env=env).split('\0')
            for path in filter(None, present):
                git('update-index', '--force-remove', '--', path, env=env)
            git('read-tree', f'--prefix={folder_path}/', f'HEAD:{folder_path}', env=env)
        put(STATE, (json.dumps({'tag': args.upstream, 'commit': theirs}, indent=2) + '\n').encode())
        tree = text('write-tree', env=env)

    message = (f'Scarlett {args.upstream[1:]}, with MSI Claw support\n\n'
               f'Takes in https://github.com/Eltarras/scarlett/releases/tag/{args.upstream}\n'
               f'by Hussein Eltarras and the Scarlett contributors (commit {theirs}).\n')
    commit = text('commit-tree', tree, '-p', 'HEAD', data=message.encode())
    git('update-ref', args.branch, commit)
    if args.notes:
        with open(args.notes, 'w', encoding='utf-8') as f:
            f.write('\n'.join(notes))
    print('\n'.join(notes) or 'Merged without anything open.')
    output(clean=not notes, commit=commit)


# ── Checks ──────────────────────────────────────────────────────────────────

def fixed_parts(source):
    """
    What an update may not change in a file that decides over the hardware: every number in it, and the helper's script
    word for word but for the C# names it takes its values from. Renaming something in the C# around it is fine.
    """
    scripts = [re.sub(r'\{\{.*?\}\}', '{{}}', s) for s in re.findall(r'"""(.*?)"""', source, re.S)]
    return re.findall(r'(?<![\w.])\d[\d_]*(?:\.\d+)?', source), scripts


def guard(args):
    """
    Whoever finished the merge, git or Claude: what the hardware gets, the app's update address and the update setup are
    still what a person decided. Anything else stops here and nothing is published.
    """
    wrong = []
    if args.before:
        for path in HARDWARE:
            before = blob(args.before, path).decode('utf-8-sig').replace('\r\n', '\n')
            try:
                with open(os.path.join(ROOT, path), encoding='utf-8-sig') as f:
                    now = f.read()
            except FileNotFoundError:
                wrong.append(f'{path} is gone')
                continue
            if fixed_parts(before) != fixed_parts(now):
                wrong.append(f'{path}: a number or the helper script was changed')
        touched = text('diff', '--name-only', args.before, '--', *OURS_ALONE, f':(exclude){STATE}')
        wrong += [f'{path} was changed, which an update never does' for path in touched.split('\n') if path]
    with open(os.path.join(ROOT, 'Scarlett/Services/UpdateCheck.Releases.cs'), encoding='utf-8-sig') as f:
        if f'private const string Repository = "{args.repository}";' not in f.read():
            wrong.append(f'the app would not look for updates at {args.repository}')
    # A marker is seven signs at the start of a line; the text files never have one otherwise.
    marked = subprocess.run(['git', 'grep', '-lE', '^(<{7}|>{7}) ', '--', '*.cs', '*.resw', '*.xaml', '*.csproj', '*.json', '*.py', '*.ps1', '*.cpp', '*.h'],
                            cwd=ROOT, capture_output=True, text=True).stdout.split()
    wrong += [f'{path} still has conflict markers' for path in marked]
    if wrong:
        raise SystemExit('Stopped:\n' + '\n'.join(wrong))
    print('Nothing that has to stay was changed.')


def stamp(args):
    version = args.version + '.0' * (3 - args.version.count('.'))
    for path in ('Scarlett/Package.appxmanifest', 'ScarlettWidget/Package.appxmanifest'):
        file = os.path.join(ROOT, path)
        with open(file, encoding='utf-8', newline='') as f:
            before = f.read()
        after, n = re.subn(r'(<Identity\b[^>]*?\bVersion=")[\d.]+(")', rf'\g<1>{version}\g<2>', before)
        if n != 1:
            raise SystemExit(f'{path}: found {n} versions, not one')
        with open(file, 'w', encoding='utf-8', newline='') as f:
            f.write(after)
    print(f'Both manifests are {version}')


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    commands = parser.add_subparsers(required=True)
    p = commands.add_parser('pick')
    p.add_argument('--releases', required=True, help="Scarlett's releases, as GitHub's API gives them")
    p.add_argument('--own-releases', required=True)
    p.set_defaults(run=pick)
    p = commands.add_parser('merge')
    p.add_argument('--upstream', required=True, help='the tag to take in')
    p.add_argument('--commit', required=True, help='where that tag was fetched to; our own releases have the same names')
    p.add_argument('--branch', default='refs/heads/update')
    p.add_argument('--notes', help='where to write what is left to do')
    p.set_defaults(run=merge)
    p = commands.add_parser('guard')
    p.add_argument('--root', help='the repository, when this copy of the tool lies elsewhere')
    p.add_argument('--before', help='the commit the update started from')
    p.add_argument('--repository', required=True, help='owner/name the app has to look at')
    p.set_defaults(run=guard)
    p = commands.add_parser('stamp')
    p.add_argument('version')
    p.set_defaults(run=stamp)
    arguments = parser.parse_args()
    if getattr(arguments, 'root', None):
        ROOT = os.path.abspath(arguments.root)
    arguments.run(arguments)

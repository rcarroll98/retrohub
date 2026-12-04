"""Resumable, offline Wikipedia game catalog. Never writes to RetroHub's live DB."""
import argparse
import hashlib
import json
import re
import sqlite3
import time
from pathlib import Path
from urllib.parse import quote

# libzim's parser does not enable Boolean OR syntax. Search each phrase separately.
QUERIES = ('video game', 'videogame', 'computer game', 'arcade game')
VERSION = '2'


def extract(html, title, path):
    from lxml import html as html_parser
    if 'ib-video-game' not in html:
        return None
    root = html_parser.fromstring(html)
    boxes = root.xpath('//table[contains(concat(" ",normalize-space(@class)," ")," ib-video-game ")]')
    if not boxes:
        return None
    box = boxes[0]
    for node in root.xpath('//sup[contains(concat(" ",normalize-space(@class)," ")," reference ")] | //script | //style'):
        node.drop_tree()
    def text(node):
        return re.sub(r'\s+', ' ', ' '.join(node.itertext())).strip()
    facts = {}
    for row in box.xpath('.//tr'):
        key, value = row.find('th'), row.find('td')
        if key is not None and value is not None:
            facts[text(key)] = text(value)
    # Ignore nested infobox paragraphs and extract the introductory prose only.
    paragraphs = []
    for p in root.xpath('//p'):
        if any(n.tag in ('table', 'aside', 'footer') for n in p.iterancestors()):
            continue
        prose = text(p)
        if len(prose) > 30:
            paragraphs.append(prose)
        if sum(map(len, paragraphs)) >= 4000 or len(paragraphs) >= 3:
            break
    qlinks = root.xpath('//li[@id="t-wikibase"]//a/@href')
    qid = re.search(r'/wiki/(Q\d+)(?:$|[?#])', qlinks[0]) if qlinks else None
    identifier = 'wd_' + qid[1] if qid else 'wiki_' + hashlib.sha256(path.encode()).hexdigest()[:24]
    def field(prefix):
        return next((v for k, v in facts.items() if k.lower().startswith(prefix)), '')
    return dict(id=identifier, title=title, wiki_title=title, path=path,
                description='\n\n'.join(paragraphs)[:4000], platforms=field('platform'),
                series=field('series'), developer=field('developer'), publisher=field('publisher'),
                release=field('release'), genres=field('genre'), modes=field('mode'),
                source_url='https://en.wikipedia.org/wiki/' + quote(title.replace(' ', '_'), safe=''),
                facts=facts)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('zim', type=Path)
    parser.add_argument('--database', type=Path, required=True)
    parser.add_argument('--limit', type=int, default=0, help='Maximum candidates this run; 0 means finish')
    parser.add_argument('--article', help='Extract one named article for verification (does not advance scan)')
    parser.add_argument('--export', type=Path, help='Export all collected records as JSONL after this run')
    args = parser.parse_args()
    from libzim.reader import Archive
    from libzim.search import Searcher, Query
    archive = Archive(args.zim.resolve())
    args.database.parent.mkdir(parents=True, exist_ok=True)
    db = sqlite3.connect(args.database)
    db.execute('PRAGMA journal_mode=WAL')
    db.executescript('''CREATE TABLE IF NOT EXISTS State(Key TEXT PRIMARY KEY,Value TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS Articles(Id TEXT PRIMARY KEY,Title TEXT NOT NULL,Path TEXT UNIQUE NOT NULL,Json TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS Failures(Path TEXT PRIMARY KEY,Error TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS ArticleTitles ON Articles(Title);''')
    def state(key, value=None):
        if value is not None:
            db.execute('INSERT OR REPLACE INTO State VALUES (?,?)', (key, str(value)))
        row = db.execute('SELECT Value FROM State WHERE Key=?', (key,)).fetchone()
        return row[0] if row else None
    identity = f'{archive.uuid}:{args.zim.stat().st_size}'
    # Older pilot scans used a narrower query. Keep their articles, reset only scan progress.
    if state('archive') and state('archive').startswith(identity + ':'):
        state('archive', identity)
        state('offset', 0)
        state('complete', 'no')
    if state('archive') not in (None, identity):
        raise SystemExit('This database belongs to a different archive/import version. Choose another database.')
    state('archive', identity)
    query_version = VERSION + ':' + json.dumps(QUERIES)
    if state('queryVersion') != query_version:
        state('queryVersion', query_version)
        state('offset', 0)
        state('queryIndex', 0)
        state('complete', 'no')
    state('source', str(args.zim.resolve()))
    state('license', 'Wikipedia text: CC BY-SA; preserve source URLs and attribution when redistributing.')
    def process(path):
        entry = archive.get_entry_by_path(path)
        if ':' in entry.title and entry.title.split(':', 1)[0] in ('Category', 'File', 'Template', 'Wikipedia', 'Help', 'Portal'):
            return
        if not args.article and db.execute('SELECT 1 FROM Articles WHERE Path=?', (path,)).fetchone():
            return
        if entry.is_redirect:
            return
        item = entry.get_item()
        if 'html' not in item.mimetype:
            return
        raw = bytes(item.content)
        if b'ib-video-game' not in raw:
            return
        record = extract(raw.decode('utf8', errors='replace'), entry.title, path)
        if record:
            db.execute('INSERT INTO Articles VALUES (?,?,?,?) ON CONFLICT(Id) DO UPDATE SET Title=excluded.Title,Path=excluded.Path,Json=excluded.Json',
                       (record['id'], record['title'], path, json.dumps(record, ensure_ascii=False)))
    if args.article:
        process(archive.get_entry_by_title(args.article).path)
        db.commit()
    else:
        if not archive.has_fulltext_index:
            raise SystemExit('Archive needs a full-text index for this importer.')
        query_index = int(state('queryIndex') or 0)
        searcher = Searcher(archive)
        offset = int(state('offset') or 0)
        examined, started = 0, time.monotonic()
        print(f'Opening {args.zim}; resume query {query_index + 1}, candidate {offset}', flush=True)
        try:
            while query_index < len(QUERIES) and (not args.limit or examined < args.limit):
                search = searcher.search(Query().set_query(QUERIES[query_index]))
                count = min(100, args.limit - examined) if args.limit else 100
                paths = list(search.getResults(offset, count))
                if not paths:
                    query_index += 1
                    offset = 0
                    state('queryIndex', query_index)
                    state('offset', offset)
                    db.commit()
                    continue
                for path in paths:
                    try:
                        process(path)
                    except Exception as ex:
                        db.execute('INSERT OR REPLACE INTO Failures VALUES (?,?)', (path, str(ex)[:1000]))
                    offset += 1
                    examined += 1
                    state('offset', offset)
                db.commit()  # Data and checkpoint commit together; safe to resume after interruption.
                games = db.execute('SELECT count(*) FROM Articles').fetchone()[0]
                print(f'Query {query_index + 1}/{len(QUERIES)}; candidates {offset:,}; games {games:,}; elapsed {time.monotonic()-started:.0f}s', flush=True)
            if query_index == len(QUERIES):
                state('complete', 'yes')
                db.commit()
        except KeyboardInterrupt:
            db.commit()
            print('Paused; rerun the same command to resume.', flush=True)
    if args.export:
        args.export.parent.mkdir(parents=True, exist_ok=True)
        with args.export.open('w', encoding='utf8') as output:
            for row in db.execute('SELECT Json FROM Articles ORDER BY Id'):
                output.write(row[0] + '\n')
    print(f"Saved {db.execute('SELECT count(*) FROM Articles').fetchone()[0]:,} games; failures {db.execute('SELECT count(*) FROM Failures').fetchone()[0]}; complete={state('complete') or 'no'}", flush=True)
    db.close()


if __name__ == '__main__':
    main()

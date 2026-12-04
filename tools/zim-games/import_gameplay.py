"""Import gameplay prose for an explicit catalog target list, without scanning the ZIM."""
import argparse
import json
import re
import sqlite3
from pathlib import Path


def gameplay_text(raw):
    from lxml import html
    root = html.fromstring(raw)
    for node in root.xpath('//script|//style|//sup[contains(@class,"reference")]'):
        node.drop_tree()
    active = False
    paragraphs = []
    for node in root.iter():
        if node.tag in ('h1', 'h2'):
            heading = re.sub(r'\s+', ' ', node.text_content()).strip().lower()
            active = heading.replace('[edit]', '').strip() == 'gameplay'
        elif active and node.tag in ('p', 'li'):
            if any(parent.tag in ('table', 'aside', 'footer', 'li') for parent in node.iterancestors()):
                continue
            text = re.sub(r'\s+', ' ', node.text_content()).strip()
            if text:
                paragraphs.append(text)
    return '\n\n'.join(paragraphs)[:16000]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('zim', type=Path)
    parser.add_argument('--targets', type=Path, required=True)
    parser.add_argument('--database', type=Path, required=True)
    parser.add_argument('--stop-file', type=Path)
    parser.add_argument('--limit', type=int, default=0)
    args = parser.parse_args()
    from libzim.reader import Archive
    archive = Archive(args.zim.resolve())
    identity = str(archive.uuid)
    targets = json.loads(args.targets.read_text(encoding='utf8'))
    db = sqlite3.connect(args.database, timeout=30)
    db.executescript('''CREATE TABLE IF NOT EXISTS WikipediaGameplay(GameId TEXT PRIMARY KEY,Body TEXT NOT NULL,SourceUrl TEXT NOT NULL,Archive TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS GameplayImportProgress(GameId TEXT PRIMARY KEY,Archive TEXT NOT NULL,Status TEXT NOT NULL,Error TEXT NOT NULL);
        CREATE TRIGGER IF NOT EXISTS GameplayImportUpdated AFTER UPDATE OF Body ON WikipediaGameplay WHEN old.Body<>new.Body BEGIN
            DELETE FROM GeneratedCollectionMembers WHERE GameId=new.GameId;
            DELETE FROM CollectionProcessing WHERE GameId=new.GameId;
            DELETE FROM CollectionRetries WHERE GameId=new.GameId;
        END;
        CREATE TRIGGER IF NOT EXISTS GameplayImportAdded AFTER INSERT ON WikipediaGameplay BEGIN
            DELETE FROM GeneratedCollectionMembers WHERE GameId=new.GameId;
            DELETE FROM CollectionProcessing WHERE GameId=new.GameId;
            DELETE FROM CollectionRetries WHERE GameId=new.GameId;
        END;''')
    done = found = failed = 0
    for game in targets:
        if args.stop_file and args.stop_file.exists():
            print('Paused; completed gameplay sections are saved.', flush=True)
            break
        if args.limit and done >= args.limit:
            break
        if db.execute('SELECT 1 FROM GameplayImportProgress WHERE GameId=? AND Archive=? AND Status<>?', (game['id'], identity, 'error')).fetchone():
            continue
        try:
            entry = archive.get_entry_by_title(game['wikiTitle'])
            for _ in range(5):
                if not entry.is_redirect:
                    break
                entry = entry.get_redirect_entry()
            section = gameplay_text(bytes(entry.get_item().content).decode('utf8', errors='replace'))
            if section:
                db.execute('INSERT INTO WikipediaGameplay VALUES (?,?,?,?) ON CONFLICT(GameId) DO UPDATE SET Body=excluded.Body,SourceUrl=excluded.SourceUrl,Archive=excluded.Archive', (game['id'], section, game['sourceUrl'], identity))
                found += 1
            db.execute('INSERT OR REPLACE INTO GameplayImportProgress VALUES (?,?,?,?)', (game['id'], identity, 'imported' if section else 'no-section', ''))
        except Exception as ex:
            failed += 1
            db.execute('INSERT OR REPLACE INTO GameplayImportProgress VALUES (?,?,?,?)', (game['id'], identity, 'error', str(ex)[:1000]))
        db.commit()
        done += 1
        if done % 50 == 0:
            print(f'Gameplay: processed={done}; imported={found}; errors={failed}', flush=True)
    print(f'Gameplay run finished: processed={done}; imported={found}; errors={failed}', flush=True)
    db.close()


if __name__ == '__main__':
    main()

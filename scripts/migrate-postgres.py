"""Copy the local application database into an empty PostgreSQL database."""
import os
from pathlib import Path
import re
import secrets
import sqlite3
import subprocess
import sys

root = Path(__file__).resolve().parents[1]
api = root / 'backend/src/CreatorPulse.API'
local = root / 'artifacts/pg-local/user'
bin_dir = Path(os.environ.get('PG_BIN', 'C:/Program Files/PostgreSQL/16/bin'))
app = local / 'app-password'
port = '55433'
db = 'creatorpulse'
role = 'creatorpulse_app'

def query(sql, admin=False):
    pg = os.environ.copy()
    pg['PGPASSWORD'] = ((local / 'password') if admin else app).read_text().strip()
    pg['PGCLIENTENCODING'] = 'UTF8'
    cmd = [bin_dir / 'psql.exe','-X','-qAt','-v','ON_ERROR_STOP=1',
           '-h','127.0.0.1','-p',port,'-U','postgres' if admin else role,
           '-d','postgres' if admin else db]
    p = subprocess.run(cmd, env=pg, input=sql.encode(), capture_output=True)
    if p.returncode:
        # Never print statements, parameter values, COPY rows or credentials.
        err = p.stderr.decode(errors='replace')
        reason = next((x for x in ['connection refused','already exists','permission denied','invalid input syntax','authentication failed','violates','does not exist','syntax error','duplicate key','could not connect'] if x in err.lower()),'SQL operation failed')
        raise RuntimeError(reason)
    return p.stdout.decode().strip()

def field(value):
    if value is None:
        return r'\N'
    return str(value).replace('\\','\\\\').replace('\n','\\n').replace('\r','\\r').replace('\t','\\t')

def transfer():
    source = sqlite3.connect((api/'creatorpulse.db').as_uri()+'?mode=ro',uri=True)
    source.execute('BEGIN')
    assert source.execute('PRAGMA integrity_check').fetchone()==('ok',)
    assert not source.execute('PRAGMA foreign_key_check').fetchall()
    tables = 'Users AspNetRoles AspNetUserClaims AspNetRoleClaims AspNetUserRoles AspNetUserLogins AspNetUserTokens SocialAccounts SocialAccountCredentials SocialContent MetricSnapshots SynchronizationHistory Watchlist DailyReports OAuthUses Evidence CreatorNotes SyncLeases AnalysisLimits CompetitorVideos ContentRefresh BriefingJobs'.split()
    names = {r[0] for r in source.execute("SELECT name FROM sqlite_master WHERE type='table'") if not r[0].startswith(('sqlite_', '__EF'))}
    if 'TrackedIdeas' in names:
        tables.append('TrackedIdeas')
    if names != set(tables):
        raise RuntimeError('Unexpected SQLite schema')
    if set(query("select tablename from pg_tables where schemaname='public'").splitlines()) != {t.lower() for t in tables} | {'cp_schema','trackedideas'}:
        raise RuntimeError('Unexpected PostgreSQL schema')
    sql = ['BEGIN;', 'LOCK TABLE '+','.join(tables)+' IN ACCESS EXCLUSIVE MODE;']
    counts = []
    for table in tables:
        rows = source.execute('SELECT * FROM '+table)
        cols = [c[0] for c in rows.description]
        if not all(re.fullmatch('[A-Za-z0-9_]+',c) for c in cols):
            raise RuntimeError('Unexpected column')
        sql.append(f"DO $$ BEGIN IF EXISTS (SELECT FROM {table}) THEN RAISE EXCEPTION 'target occupied'; END IF; END $$;")
        sql.append('COPY '+table+' ('+','.join(cols)+') FROM STDIN;')
        count = 0
        for row in rows:
            sql.append('\t'.join(map(field,row)))
            count+=1
        sql.append(r'\.')
        counts.append(f'{table}|{count}')
        sql.append(f"DO $$ BEGIN IF (SELECT count(*) FROM {table}) <> {count} THEN RAISE EXCEPTION 'row mismatch'; END IF; END $$;")
        if table.endswith('Claims') and count:
            sql.append(f"SELECT setval(pg_get_serial_sequence('{table.lower()}','id'),max(id)) FROM {table};")
    sql.append('COMMIT;')
    query('\n'.join(sql)+'\n')
    source.close()
    report=query(' UNION ALL '.join(f"SELECT '{t}',count(*) FROM {t}" for t in tables))
    if sorted(report.splitlines()) != sorted(counts):
        raise RuntimeError('Verification failed')
    print(report,flush=True)

if __name__ == '__main__':
    if not app.exists():
        app.write_text(secrets.token_hex(32))
    if not query("SELECT 1 FROM pg_roles WHERE rolname='creatorpulse_app'",True):
        query("CREATE ROLE creatorpulse_app LOGIN PASSWORD '"+app.read_text().strip()+"';",True)
    if not query("SELECT 1 FROM pg_database WHERE datname='creatorpulse'",True):
        query('CREATE DATABASE creatorpulse OWNER creatorpulse_app;',True)
    conn = f'Host=127.0.0.1;Port={port};Database={db};Username={role};Timezone=UTC;Timeout=180;Command Timeout=180;Password='+app.read_text().strip()
    env = dict(os.environ,ConnectionStrings__DefaultConnection=conn)
    cmd = ['dotnet',root/'artifacts/pg-local/build/CreatorPulse.API.dll','--check-schema']
    subprocess.run(cmd,cwd=api,env=env,check=True)
    if '--check-only' not in sys.argv:
        transfer()
        subprocess.run(cmd,cwd=api,env=env,check=True)
        (local/'migrated').touch()

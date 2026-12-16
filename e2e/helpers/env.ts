import { execFileSync } from 'node:child_process';
import path from 'node:path';

export const BASE_URL = process.env.E2E_BASE_URL ?? 'http://localhost:4200';

/** Meets the password rules (10+ characters, a letter and a digit); shared by every throw-away account. Random per run (see playwright.config.ts). */
export const PASSWORD = process.env.E2E_PASSWORD ?? 'unset-run-through-playwright';

const REPOSITORY_ROOT = path.resolve(__dirname, '..', '..');

/**
 * Runs one SQL statement in the PostgreSQL of the stack. Used only to do what no API allows on purpose: promote a
 * throw-away account to Admin or SuperAdmin (the integration tests do the same straight in the database).
 */
export function sql(statement: string): string {
  // Without Docker (local.mjs): the temporary cluster of the run.
  if (process.env.E2E_PSQL) {
    const args = ['-h', 'localhost', '-p', process.env.E2E_PG_PORT!, '-U', 'keke', '-d', 'kekebeauty', '-XtAc', statement];
    return execFileSync(process.env.E2E_PSQL, args, { encoding: 'utf8', env: { ...process.env, PGCLIENTENCODING: 'UTF8' } }).trim();
  }
  return execFileSync(
    'docker',
    ['compose', 'exec', '-T', 'postgres', 'psql', '-U', 'keke', '-d', 'kekebeauty', '-tAc', statement],
    { cwd: REPOSITORY_ROOT, encoding: 'utf8', env: { ...process.env, MSYS_NO_PATHCONV: '1' } },
  ).trim();
}

export function uniqueEmail(prefix: string): string {
  return `${prefix}${Date.now().toString(36)}${Math.random().toString(36).slice(2, 8)}@example.com`;
}

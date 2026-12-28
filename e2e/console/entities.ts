import { spawnSync } from 'node:child_process';
import path from 'node:path';

/**
 * Made-up participants, artifacts, negotiations and offers for the list and
 * detail pages, written straight into the run's database by
 * seed_entities.py (which refuses any other database). Every call starts
 * from the same rows, so a test that empties a table can put them back.
 *
 * What is there after a seed:
 *   - 205 participants (Alex Rivera, Blair Chen, Casey Novak who is
 *     suspended, Dana Okafor, Eli Moreau, and "Seed participant 001" to
 *     "200", every tenth suspended), and Robin Hart, soft-deleted;
 *   - 205 artifacts (Red bicycle, Oak desk, Vintage camera, Garden tools,
 *     Pine bookcase, which is Reserved, "Seed artifact 001" to "200"), and
 *     Broken lamp, soft-deleted;
 *   - 31 negotiations, Open, Closed, Expired, and on Pine bookcase one
 *     Agreed (with its holding reservation) and one Paused; one soft-deleted;
 *   - 1,236 offers in five statuses (none Withdrawn), one soft-deleted;
 *   - no report, unless asked for: then seven open ones and 60 dismissed
 *     (seed_entities.py, REPORT ROWS).
 * With `holds` (T61): Garden tools is Held and Vintage camera is Paused, each
 * with an open hold.
 */

const DB = process.env.SIGN_IN_E2E_DB ?? '';
const PYTHON = process.env.SIGN_IN_E2E_PYTHON ?? '';

export type Seeded = {
  participants: Record<string, { id: string; sub: string }>;
  artifacts: Record<string, string>;
  negotiations: Record<'bicycle' | 'desk' | 'camera' | 'tools' | 'second-bicycle' | 'deleted' | 'agreed' | 'paused', string>;
  offers: Record<'terms' | 'accepted' | 'superseded' | 'deleted' | 'agreed' | 'frozen', string>;
  counts: { participants: number; offers: number };
};

/** The open reports, oldest first; with them, 60 dismissed ones. */
export type ReportsSeeded = Seeded & {
  reports: Record<'bicycle' | 'bicycle-again' | 'eli' | 'alex' | 'camera' | 'lamp' | 'casey', string>;
};

/** With `photos`: their ids, in their order. */
export type PhotosSeeded = { photos: string[] };

type Table = 'Participants' | 'Artifacts' | 'Negotiations' | 'Offers';

/**
 * `edit`: also the rows edit.spec.ts changes (seed_entities.py, EDIT ROWS); `reports`: also the
 * REPORT ROWS; `holds`: two listings on hold, for field-checks.spec.ts (HOLD ROWS); `words`: Red
 * bicycle on hold for listed words, for held-listings.spec.ts (WORD HOLD); `photos`: three photos of
 * Red bicycle, for the same (PHOTOS).
 */
export function seedEntities(options: { empty?: Table[]; edit?: boolean; reports?: boolean; holds?: boolean; words?: boolean; photos?: boolean } = {}): Seeded {
  if (!DB || !PYTHON) throw new Error('SIGN_IN_E2E_DB and SIGN_IN_E2E_PYTHON are not set: start the suite with e2e/console/run.sh');
  const run = runEntitySeedScript({
    db: DB,
    empty: options.empty ?? [],
    ...(options.edit ? { edit: true } : {}),
    ...(options.reports ? { reports: true } : {}),
    ...(options.holds ? { holds: true } : {}),
    ...(options.words ? { words: true } : {}),
    ...(options.photos ? { photos: true } : {}),
  });
  if (run.status !== 0) throw new Error(`seeding the entities failed: ${run.stderr}`);
  return JSON.parse(run.stdout) as Seeded;
}

/** Runs seed_entities.py with the given request. The script decides whether it will touch the database named in it. */
export function runEntitySeedScript(request: Record<string, unknown>): { status: number | null; stdout: string; stderr: string } {
  const run = spawnSync(PYTHON, [path.join(__dirname, 'seed_entities.py')], {
    input: JSON.stringify(request),
    encoding: 'utf8',
    timeout: 60_000,
  });
  return { status: run.status, stdout: run.stdout, stderr: run.stderr };
}

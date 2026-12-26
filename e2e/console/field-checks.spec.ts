import { spawnSync } from 'node:child_process';
import path from 'node:path';
import { test, expect, type Locator, type Page, type Request } from '@playwright/test';
import { expectNoSeriousAxeFindings } from './axe';
import { seedEntities, type Seeded } from './entities';
import { authenticatorCode, seedOwner, type Owner } from '../sign-in/owner';
import { answerCloudflare } from '../signed-out/cloudflare';

/**
 * S-E3 Field checks (T61; A6, E1.8; task document 3.3 and T61-18) and a listing's hold on S-B2 and
 * S-B7, against the real app and its API, signed in through the real pages. Start it with
 * e2e/console/run.sh.
 *
 * What the server writes into the pages, and every rule of the writes, is proven by the .NET tests
 * (AdminFieldChecksTests, AdminFieldChecksPageTests, FieldTermProposalTests); these prove what the
 * browser adds: the page from the nav, in its policy; a chain's Edit with the server's sentence
 * under its steps, then its one PUT with If-Match; Add a word and its one POST; the delete dialog
 * and its one DELETE; Approve and Reject and their one POST each; axe on the view, the forms, the
 * error state and the dialog; 320 px; the note said after a change moving nothing below it; the
 * list's filter "Has an open hold"; and Release with its dialog and its one POST.
 *
 * Every test starts from the setup of a new engine with two words waiting (field_check_rows.py),
 * and the suites after this one find the setup of a new engine and no listing on hold.
 */

const ORIGIN = 'https://admin.core.dealoware.com';
const SIGN_IN = '/admin/sign-in';
const CODE = '/admin/sign-in/code';
const PAGE = '/admin/settings/field-checks';
const API = '/admin/api/field-checks';
const DB = process.env.SIGN_IN_E2E_DB ?? '';
const PYTHON = process.env.SIGN_IN_E2E_PYTHON ?? '';
const PASS_TOKEN = process.env.CONSOLE_E2E_TURNSTILE_TOKEN ?? '';
const ARTIFACTS = process.env.CONSOLE_E2E_ARTIFACTS;

const KINDS = ['Intent', 'Name', 'Description and facts', 'Properties', 'Location', 'Currency or unit'];
const EDIT_TOKEN = /^"\d+-[0-9a-f]{16}"$/;
const NO_STEPS = 'A chain has 1 to 5 steps.';
const TERM_INVALID = 'Enter 1 to 100 letters, digits and spaces.';
const NOT_SAVED = 'Your changes were not saved. Check the fields marked.';
const SAVED = 'Chain saved.';
const ADDED = 'Word added.';
const DELETED = 'Entry deleted.';
const APPROVED = 'Word approved and added to its list.';
const REJECTED = 'Word rejected.';
const CONFLICT = 'This record changed after you opened it. Reload it and try again.';

let owner: Owner;
let seeded: Seeded;
let cspMessages: string[] = [];
let pageErrors: string[] = [];

function engine(): string {
  return test.info().project.name;
}

async function shot(page: Page, name: string): Promise<void> {
  if (!ARTIFACTS) return;
  const before = cspMessages.length;
  await page.screenshot({ path: `${ARTIFACTS}/${name}.png`, fullPage: true });
  if (engine() === 'webkit') {
    await page.waitForTimeout(150);
    cspMessages = cspMessages.filter((text, index) => index < before || !/apply a stylesheet/i.test(text));
  }
}

async function signIn(page: Page): Promise<void> {
  await page.goto(SIGN_IN);
  await expect(page.locator('#sign-in-form')).toBeVisible();
  await page.locator('#email').fill(owner.email);
  await page.locator('#password').fill(owner.password);
  await page.getByRole('button', { name: 'Continue', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + CODE, { timeout: 15_000 });
  await page.locator('#code').fill(authenticatorCode(owner.secret!));
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + '/admin/');
  await page.waitForLoadState('load');
}

/** The page has loaded and its stylesheet applies (a nav link is 2.5rem tall): only then is axe or a size fair. */
async function expectStyled(page: Page): Promise<void> {
  await page.waitForLoadState('load');
  const link = page.getByRole('navigation', { name: 'Admin' }).getByRole('link').first();
  await expect.poll(() => link.evaluate((el) => getComputedStyle(el).minHeight)).toBe('40px');
}

async function open(page: Page, address: string): Promise<void> {
  await page.goto(address);
  await expectStyled(page);
}

/** Runs field_check_rows.py with the given request. The script decides whether it will touch the database named in it. */
function runRowsScript(request: Record<string, unknown>): { status: number | null; stderr: string } {
  const run = spawnSync(PYTHON, [path.join(__dirname, 'field_check_rows.py')], {
    input: JSON.stringify(request),
    encoding: 'utf8',
    timeout: 30_000,
  });
  return { status: run.status, stderr: run.stderr };
}

/** The setup of a new engine: no stored chain, no entry; and the given words waiting in the queue. */
function setFieldChecks(proposals: { kind: string; list: string; term: string }[] = []): void {
  const run = runRowsScript({ db: DB, proposals });
  if (run.status !== 0) throw new Error(`field_check_rows.py failed: ${run.stderr}`);
}

/** Every request of these methods the page sends to its API, from here on. */
function writesOf(page: Page): Request[] {
  const sent: Request[] = [];
  page.on('request', (r) => {
    if (r.method() !== 'GET' && new URL(r.url()).pathname.startsWith('/admin/api/')) sent.push(r);
  });
  return sent;
}

const live = (page: Page) => page.locator('#console-status');
const chainNamed = (page: Page, name: string): Locator =>
  page.locator('.fc-chain', { has: page.getByRole('heading', { level: 3, name, exact: true }) });
const wordRow = (page: Page, table: string, word: string | RegExp): Locator =>
  page.locator(`${table} tbody tr`, { has: page.locator('.fc-word', { hasText: word }) });

test.beforeEach(async ({ page }) => {
  seeded = seedEntities({ holds: true });
  setFieldChecks([
    { kind: 'description', list: 'refuse', term: 'made up word' },
    { kind: 'subject', list: 'accept', term: 'second made up word' },
  ]);
  owner = seedOwner({ enrolled: true });
  cspMessages = [];
  pageErrors = [];
  page.on('console', (message) => {
    const text = message.text();
    if (!/content[- ]security[- ]policy/i.test(text)) return;
    if (text.includes('/favicon.ico')) return;
    const at = new URL(page.url()).pathname;
    if (at.startsWith('/admin/api/') || at.startsWith('/admin/assets/')) return;
    cspMessages.push(text);
  });
  page.on('pageerror', (error) => pageErrors.push(error.message));
  await answerCloudflare(page, { token: PASS_TOKEN });
});

test.afterEach(() => {
  expect(cspMessages).toEqual([]);
  expect(pageErrors).toEqual([]);
});

test.afterAll(() => {
  setFieldChecks();
  seedEntities();
});

test('S-E3 from the nav after Default strategies: both services off, six chains, the lists, the queue; the engine settings\' part; axe; 320 px', async ({ page }) => {
  await signIn(page);
  const nav = page.getByRole('navigation', { name: 'Admin' });
  const labels = await nav.getByRole('link').allTextContents();
  expect(labels.indexOf('Field checks')).toBe(labels.indexOf('Default strategies') + 1);
  await nav.getByRole('link', { name: 'Field checks', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + PAGE);
  await expectStyled(page);
  await expect(page).toHaveTitle('Field checks · Dealoware admin');
  await expect(page.locator('h1')).toHaveText('Field checks');
  await expect(nav.locator('[aria-current="page"]')).toHaveText('Field checks');

  await expect(page.locator('#fc-root h2')).toHaveText(['Outside services', 'Chains', 'Word lists', 'Proposed words']);
  await expect(page.locator('#fc-outside dd')).toHaveCount(2);
  for (const service of await page.locator('#fc-outside dd').all()) await expect(service).toHaveText(/^Off\./);
  await expect(page.locator('.fc-chain h3')).toHaveText(KINDS);
  for (const kind of KINDS) {
    const chain = chainNamed(page, kind);
    await expect(chain.locator('.badges')).toHaveText('Starting setup');
    await expect(chain.locator('.fc-steps li')).toHaveCount(1);
    await expect(chain.locator('.fc-end-rule')).toHaveText('Allow');
    await expect(chain.getByRole('button', { name: `Edit ${kind}`, exact: true })).toBeVisible();
    await expect(chain.locator('.fc-form')).toBeHidden();
  }
  await expect(page.locator('#fc-list-refuse')).toHaveText('No refused entries.');
  await expect(page.locator('#fc-list-accept')).toHaveText('No accepted entries.');
  await expect(page.locator('#fc-proposals tbody tr')).toHaveCount(2);
  await expect(page.getByRole('button', { name: 'Add a word', exact: true })).toBeVisible();
  await expectNoSeriousAxeFindings(page, 'field_checks_view');
  await shot(page, 'field_checks_desktop');

  await page.setViewportSize({ width: 320, height: 800 });
  await expectStyled(page);
  const wide = () => page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth);
  expect(await wide()).toBe(false);
  await page.getByRole('button', { name: 'Add a word', exact: true }).click();
  await page.getByRole('button', { name: 'Edit Name', exact: true }).click();
  expect(await wide()).toBe(false);
  await expectNoSeriousAxeFindings(page, 'field_checks_320');
  await shot(page, 'field_checks_320');

  // The settings the page sends to: S-E1's part of the same name, reached by the link.
  await page.setViewportSize({ width: 1280, height: 900 });
  await open(page, PAGE);
  await page.getByRole('link', { name: 'Turn a service on or off in the engine settings', exact: true }).click();
  await expect(page).toHaveURL(/\/admin\/settings\/engine#/);
  await expectStyled(page);
  await expect(page.getByRole('heading', { level: 2, name: 'Field checks', exact: true })).toBeInViewport();
  await expectNoSeriousAxeFindings(page, 'field_checks_settings');
});

test('S-E3: a chain with no step is refused under its steps; then one PUT with If-Match saves two steps and an end rule; an open page left behind is told so', async ({ page, context }) => {
  await signIn(page);
  await open(page, PAGE);
  const behind = await context.newPage();
  await answerCloudflare(behind, { token: PASS_TOKEN });
  await open(behind, PAGE);

  const chain = chainNamed(page, 'Name');
  const edit = chain.getByRole('button', { name: 'Edit Name', exact: true });
  await edit.click();
  await expect(edit).toHaveAttribute('aria-expanded', 'true');
  const first = chain.getByRole('group', { name: 'Step 1', exact: true });
  const second = chain.getByRole('group', { name: 'Step 2', exact: true });
  await expect(first.getByLabel('Check', { exact: true })).toBeFocused();
  await expect(first.getByLabel('Check', { exact: true })).toHaveValue('terms');
  // What follows an answer is asked only of a step that names a check.
  await expect(second.getByLabel('When allowed', { exact: true })).toBeDisabled();
  await expectNoSeriousAxeFindings(page, 'field_checks_chain_form');

  const writes = writesOf(page);
  await first.getByLabel('Check', { exact: true }).selectOption('');
  await chain.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(chain.locator('.field-error').filter({ hasText: NO_STEPS })).toBeVisible();
  await expect(first.getByLabel('Check', { exact: true })).toHaveAttribute('aria-invalid', 'true');
  await expect(first.getByLabel('Check', { exact: true })).toBeFocused();
  await expect(live(page)).toHaveText(NOT_SAVED);
  await expectNoSeriousAxeFindings(page, 'field_checks_chain_error');
  await shot(page, 'field_checks_chain_error');
  // Cancel puts the chain in force back and gives the focus to Edit.
  await chain.getByRole('button', { name: 'Cancel', exact: true }).click();
  await expect(chain.locator('.fc-form')).toBeHidden();
  await expect(edit).toBeFocused();

  await edit.click();
  await expect(chain.locator('.field-error').filter({ hasText: NO_STEPS })).toHaveCount(0);
  await expect(first.getByLabel('Check', { exact: true })).toHaveValue('terms');
  await first.getByLabel('When allowed', { exact: true }).selectOption('next');
  await second.getByLabel('Check', { exact: true }).selectOption('always-allow');
  await expect(second.getByLabel('When allowed', { exact: true })).toBeEnabled();
  await chain.getByLabel('When no step is sure', { exact: true }).selectOption('hold');
  await chain.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(live(page)).toHaveText(SAVED);

  expect(writes.map((r) => `${r.method()} ${new URL(r.url()).pathname}`)).toEqual([
    `PUT ${API}/chains/subject`, `PUT ${API}/chains/subject`,
  ]);
  expect((await writes[1].allHeaders())['if-match']).toMatch(EDIT_TOKEN);
  const saved = writes[1].postDataJSON();
  expect(saved.endRule).toBe('hold');
  expect(saved.steps).toHaveLength(2);
  expect(saved.steps[0]).toEqual({ adapter: 'terms', onAllow: 'next', onDeny: 'stop', onUnsure: 'next' });
  expect(saved.steps[1].adapter).toBe('always-allow');

  const changed = chainNamed(page, 'Name');
  await expect(changed.locator('.badges')).toHaveText('Changed by you');
  await expect(changed.locator('.fc-steps li')).toHaveCount(2);
  await expect(changed.locator('.fc-end-rule')).toHaveText('Hold for you');
  await expect(changed.locator('.fc-form')).toBeHidden();
  await expect(chainNamed(page, 'Intent').locator('.badges')).toHaveText('Starting setup');
  // The note is said once: a reload says nothing.
  await page.reload();
  await expectStyled(page);
  await page.waitForTimeout(200);
  await expect(live(page)).toHaveText('');

  // The page opened before the save holds the old token: nothing is overwritten, and it says why.
  const stale = chainNamed(behind, 'Name');
  await stale.getByRole('button', { name: 'Edit Name', exact: true }).click();
  await stale.getByLabel('When no step is sure', { exact: true }).selectOption('refuse');
  await stale.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(live(behind)).toHaveText(CONFLICT);
  await expect(stale.locator('.fc-form-error')).toHaveText(CONFLICT);
  await page.reload();
  await expect(chainNamed(page, 'Name').locator('.fc-end-rule')).toHaveText('Hold for you');
  await behind.close();
});

test('S-E3: Add a word: refused under its field, then one POST; Delete it in the dialog: Escape keeps it, one DELETE; axe', async ({ page }) => {
  await signIn(page);
  await open(page, PAGE);
  const writes = writesOf(page);
  const add = page.getByRole('button', { name: 'Add a word', exact: true });
  await add.click();
  await expect(add).toHaveAttribute('aria-expanded', 'true');
  const form = page.locator('#fc-new-form');
  const word = form.getByLabel('Word or phrase', { exact: true });
  await expect(word).toBeFocused();
  await expectNoSeriousAxeFindings(page, 'field_checks_add');
  await word.fill('!!!');
  await form.getByRole('button', { name: 'Add', exact: true }).click();
  await expect(page.locator('#fc-new-term-error')).toHaveText(TERM_INVALID);
  await expect(word).toHaveAttribute('aria-invalid', 'true');
  await expect(word).toBeFocused();
  await expect(live(page)).toHaveText(NOT_SAVED);

  await word.fill('Invented-Item');
  await form.getByLabel('Kind of field', { exact: true }).selectOption({ label: 'Name' });
  // Enter in the field sends the form.
  await word.press('Enter');
  await expect(live(page)).toHaveText(ADDED);
  expect(writes.map((r) => `${r.method()} ${new URL(r.url()).pathname}`)).toEqual([`POST ${API}/terms`, `POST ${API}/terms`]);
  expect(writes[1].postDataJSON()).toEqual({ term: 'Invented-Item', list: 'refuse', kind: 'subject' });
  // Kept in its matching form, on its list.
  const row = wordRow(page, '#fc-list-refuse', 'invented item');
  await expect(row).toHaveCount(1);
  await expect(row.locator('td').nth(1)).toHaveText('Name');

  const remove = row.getByRole('button', { name: 'Delete invented item', exact: true });
  await remove.click();
  const dialog = page.getByRole('dialog', { name: 'Delete this entry?' });
  await expect(dialog).toBeVisible();
  await expect(dialog.locator('#fc-delete-word')).toHaveText('invented item');
  await expect(dialog.getByRole('button', { name: 'Cancel', exact: true })).toBeFocused();
  await expectNoSeriousAxeFindings(page, 'field_checks_delete');
  await shot(page, 'field_checks_delete');
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(remove).toBeFocused();
  expect(writes).toHaveLength(2);

  await remove.click();
  await dialog.getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(live(page)).toHaveText(DELETED);
  expect(writes).toHaveLength(3);
  expect(writes[2].method()).toBe('DELETE');
  await expect(page.locator('#fc-list-refuse')).toHaveText('No refused entries.');
});

test('S-E3: the queue: Approve puts the word on its list, Reject takes it away; one POST each with the word\'s own token', async ({ page }) => {
  await signIn(page);
  await open(page, PAGE);
  const writes = writesOf(page);
  const wanted = wordRow(page, '#fc-proposals', /^made up word$/);
  await expect(wanted).toHaveCount(1);
  const id = await wanted.getAttribute('data-id');
  const token = await wanted.getAttribute('data-etag');
  expect(token).toMatch(EDIT_TOKEN);
  await wanted.getByRole('button', { name: 'Approve made up word', exact: true }).click();
  await expect(live(page)).toHaveText(APPROVED);
  expect(writes.map((r) => `${r.method()} ${new URL(r.url()).pathname}`)).toEqual([`POST ${API}/proposals/${id}/approve`]);
  expect((await writes[0].allHeaders())['if-match']).toBe(token);
  expect(writes[0].postData()).toBeNull();
  await expect(wordRow(page, '#fc-list-refuse', 'made up word')).toHaveCount(1);
  await expect(page.locator('#fc-proposals tbody tr')).toHaveCount(1);

  await page.getByRole('button', { name: 'Reject second made up word', exact: true }).click();
  await expect(live(page)).toHaveText(REJECTED);
  expect(writes).toHaveLength(2);
  expect(new URL(writes[1].url()).pathname).toMatch(/\/reject$/);
  await expect(page.locator('#fc-proposals')).toHaveText('No proposed words.');
  await expect(page.locator('#fc-list-accept')).toHaveText('No accepted entries.');
  await expectNoSeriousAxeFindings(page, 'field_checks_queue_done');
});

test('S-E3: the note said after a change moves nothing: the page stays put, at full width and at 320 px', async ({ page }) => {
  await signIn(page);
  // The page's clock holds still, so the note (said 50 ms after the page has loaded anew) waits
  // until it is let go. A second ahead: the test runner's clock can be a few milliseconds behind
  // the page's, and pausing at an earlier time fails.
  await page.clock.install();
  await page.clock.pauseAt(Date.now() + 1_000);
  for (const width of [1280, 320]) {
    await page.setViewportSize({ width, height: 900 });
    await open(page, PAGE);
    await page.getByRole('button', { name: 'Add a word', exact: true }).click();
    await page.locator('#fc-new-term').fill(`invented item ${width}`);
    const loaded = page.waitForEvent('load');
    await page.locator('#fc-new-form').getByRole('button', { name: 'Add', exact: true }).click();
    await loaded;
    await expectStyled(page);
    await expect(live(page)).toHaveText('');

    // Tops in the page, not on the screen: a scroll the browser makes to keep what is in view
    // in place would hide a move.
    const where = async () => ({
      root: await page.locator('#fc-root').evaluate((el) => el.getBoundingClientRect().top + window.scrollY),
      live: await live(page).evaluate((el) => el.getBoundingClientRect().height),
    });
    const before = await where();
    await page.clock.runFor(100);
    await expect(live(page)).toHaveText(ADDED);
    const after = await where();
    expect(Math.abs(after.root - before.root)).toBeLessThanOrEqual(1);
    expect(Math.abs(after.live - before.live)).toBeLessThanOrEqual(1);
    expect(before.live).toBeGreaterThan(0);
  }
  await page.clock.resume();
});

test('a listing on hold: the list\'s filter and its chip; Release asks first, sends one POST and says so; a paused one keeps its status; axe', async ({ page }) => {
  await signIn(page);
  await open(page, '/admin/artifacts');
  await page.getByLabel('Has an open hold', { exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + '/admin/artifacts?onHold=true');
  await expectStyled(page);
  await expect(page.getByLabel('Has an open hold', { exact: true })).toBeChecked();
  await expect(page.locator('#list-table tbody tr')).toHaveCount(2);
  await expect(page.locator('#chips')).toContainText('Hold: Open');
  const statusOf = (name: string) => page.locator('#list-table tbody tr', { hasText: name }).locator('.badge');
  await expect(statusOf('Garden tools')).toHaveText(['Held']);
  await expect(statusOf('Vintage camera')).toHaveText(['Paused', 'On hold']);
  await expectNoSeriousAxeFindings(page, 'list_artifacts_on_hold');
  await shot(page, 'list_artifacts_on_hold');

  const tools = seeded.artifacts['Garden tools'];
  await page.getByRole('link', { name: 'Garden tools', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/admin/artifacts/${tools}`));
  await expectStyled(page);
  await expect(page.locator('#hold-why')).toHaveText('Field check, Description and facts: the text is on no list');
  await expect(page.locator('.details .badge')).toHaveText(['Held']);

  const writes = writesOf(page);
  const release = page.getByRole('button', { name: 'Release listing', exact: true });
  await release.click();
  const dialog = page.getByRole('dialog', { name: 'Release this listing?' });
  await expect(dialog).toBeVisible();
  await expect(dialog.locator('#action-dialog-body')).toContainText('It becomes Active');
  await expect(dialog.getByRole('button', { name: 'Keep on hold', exact: true })).toBeFocused();
  await expectNoSeriousAxeFindings(page, 'listing_release_dialog');
  await shot(page, 'listing_release_dialog');
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(release).toBeFocused();
  expect(writes).toHaveLength(0);

  await release.click();
  await dialog.getByRole('button', { name: 'Release listing', exact: true }).click();
  await expect(live(page)).toHaveText('Listing released.');
  expect(writes.map((r) => `${r.method()} ${new URL(r.url()).pathname}`)).toEqual([`POST /admin/api/artifacts/${tools}/release`]);
  expect((await writes[0].allHeaders())['if-match']).toMatch(EDIT_TOKEN);
  expect(writes[0].postData()).toBeNull();
  await expect(page.locator('.details .badge')).toHaveText(['Active']);
  await expect(page.locator('#hold-why')).toHaveCount(0);
  await expect(release).toHaveCount(0);

  // The paused one keeps its status and loses its hold.
  await open(page, `/admin/artifacts/${seeded.artifacts['Vintage camera']}`);
  await expect(page.locator('#hold-why')).toHaveText('Field check, Name: the text is on no list');
  await release.click();
  await expect(dialog.locator('#action-dialog-body')).toContainText('It stays Paused');
  await dialog.getByRole('button', { name: 'Release listing', exact: true }).click();
  await expect(live(page)).toHaveText('Listing released.');
  await expect(page.locator('.details .badge')).toHaveText(['Paused']);
  await expect(page.locator('#hold-why')).toHaveCount(0);
  await open(page, '/admin/artifacts?onHold=true');
  await expect(page.locator('#list-miss')).toHaveText('No results match these filters.');
});

test('the field check seeding script works on this run\'s own database only', async () => {
  for (const db of ['', null, 42, 'dealoware.db', path.join(__dirname, 'e2e.db')]) {
    const run = runRowsScript({ db });
    expect(run.status, `db = ${JSON.stringify(db)}`).toBe(1);
    expect(run.stderr).toContain('database of a browser-test run');
  }
});

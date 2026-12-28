import { spawnSync } from 'node:child_process';
import path from 'node:path';
import { test, expect, type Locator, type Page, type Request } from '@playwright/test';
import { expectNoSeriousAxeFindings } from './axe';
import { authenticatorCode, seedOwner, type Owner } from '../sign-in/owner';
import { answerCloudflare } from '../signed-out/cloudflare';

/**
 * S-E4 Prohibited list (T23; A5; task document 3.11, T23-60 and the editor's half of T23-63),
 * against the real app and its API, signed in through the real pages. Start it with
 * e2e/console/run.sh.
 *
 * What the server writes into the page, and every rule of the writes, is proven by the .NET tests
 * (AdminProhibitedListTests, AdminProhibitedListPageTests); these prove what the browser adds: the
 * page from the nav, in its policy; a word refused under its field, then its one POST; a change and
 * its one PATCH with If-Match; an open page left behind; a category added and set to Hold; the
 * delete dialog and its two steps; the keyboard; axe on the view, the forms, the error state and
 * the dialog; 320 px; and the note said after a change moving nothing below it.
 *
 * Every test starts from the list of a new engine (prohibited_list_rows.py), and the suites after
 * this one find it.
 */

const ORIGIN = 'https://admin.core.dealoware.com';
const SIGN_IN = '/admin/sign-in';
const CODE = '/admin/sign-in/code';
const PAGE = '/admin/prohibited-list';
const API = '/admin/api/prohibited-list';
const DB = process.env.SIGN_IN_E2E_DB ?? '';
const PYTHON = process.env.SIGN_IN_E2E_PYTHON ?? '';
const PASS_TOKEN = process.env.CONSOLE_E2E_TURNSTILE_TOKEN ?? '';
const ARTIFACTS = process.env.CONSOLE_E2E_ARTIFACTS;

const HEADINGS = [
  'Stolen property', 'Weapons', 'Another person\'s identity documents', 'Controlled substances',
  'Sexual, gory or hateful pictures', 'Words without a category',
];
const PICTURES = 'Sexual, gory or hateful pictures';
const EDIT_TOKEN = /^"\d+-[0-9a-f]{16}"$/;
const FROM_NOW_ON = 'A change counts for listings created or edited from now on, with their photos. Listings already published are not checked again.';
const PHOTOS_HELD = 'Photos of these are always held for you.';
const NUDITY_REFUSED = 'Clear nudity in a photo is refused. Gore, hate symbols and doubtful nudity are always held for you.';
const NUDITY_HELD = 'Clear nudity in a photo is held for you. Gore, hate symbols and doubtful nudity are always held for you.';
const REPEATED = 'This is on the list already. Capitals, accents and punctuation make no difference.';
const HAS_WORDS = 'This category still has words. Delete them, or move them to another category, first.';
const NOT_SAVED = 'Your changes were not saved. Check the fields marked.';
const ADDED = 'Added to the list.';
const SAVED = 'Changes saved.';
const DELETED = 'Deleted from the list.';
const CONFLICT = 'This record changed after you opened it. Reload it and try again.';

let owner: Owner;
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

/** Runs prohibited_list_rows.py with the given request. The script decides whether it will touch the database named in it. */
function runRowsScript(request: Record<string, unknown>): { status: number | null; stderr: string } {
  const run = spawnSync(PYTHON, [path.join(__dirname, 'prohibited_list_rows.py')], {
    input: JSON.stringify(request),
    encoding: 'utf8',
    timeout: 30_000,
  });
  return { status: run.status, stderr: run.stderr };
}

/** The list of a new engine: its starting rows and nothing else. */
function resetList(): void {
  const run = runRowsScript({ db: DB });
  if (run.status !== 0) throw new Error(`prohibited_list_rows.py failed: ${run.stderr}`);
}

/** Every request of these methods the page sends to its API, from here on. */
function writesOf(page: Page): Request[] {
  const sent: Request[] = [];
  page.on('request', (r) => {
    if (r.method() !== 'GET' && new URL(r.url()).pathname.startsWith('/admin/api/')) sent.push(r);
  });
  return sent;
}

const linesOf = (writes: Request[]) => writes.map((r) => `${r.method()} ${new URL(r.url()).pathname}`);
const live = (page: Page) => page.locator('#console-status');
const categoryNamed = (page: Page, name: string): Locator =>
  page.locator('.pl-category', { has: page.getByRole('heading', { level: 2, name, exact: true }) });
const wordRow = (page: Page, word: string): Locator =>
  page.locator('#pl-root tbody tr', { has: page.locator('.pl-text').getByText(word, { exact: true }) });

test.beforeEach(async ({ page }) => {
  resetList();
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
  resetList();
});

test('S-E4 from the nav after Field checks: the categories, their words, the lines on photos; axe; 320 px', async ({ page }) => {
  await signIn(page);
  const nav = page.getByRole('navigation', { name: 'Admin' });
  const labels = await nav.getByRole('link').allTextContents();
  expect(labels.indexOf('Prohibited list')).toBe(labels.indexOf('Field checks') + 1);
  await nav.getByRole('link', { name: 'Prohibited list', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + PAGE);
  await expectStyled(page);
  await expect(page).toHaveTitle('Prohibited list · Dealoware admin');
  await expect(page.locator('h1')).toHaveText('Prohibited list');
  await expect(nav.locator('[aria-current="page"]')).toHaveText('Prohibited list');

  await expect(page.locator('#pl-from-now-on')).toHaveText(FROM_NOW_ON);
  await expect(page.locator('#pl-root h2')).toHaveText(HEADINGS);
  await expect(categoryNamed(page, 'Weapons').locator('.pl-photos')).toHaveText(PHOTOS_HELD);
  await expect(categoryNamed(page, 'Controlled substances').locator('.pl-photos')).toHaveText(PHOTOS_HELD);
  await expect(categoryNamed(page, PICTURES).locator('.pl-photos')).toHaveText(NUDITY_REFUSED);
  await expect(page.locator('.pl-photos')).toHaveCount(3);
  await expect(wordRow(page, 'rifle').locator('.pl-outcome')).toHaveText('Hold');
  await expect(page.getByRole('button', { name: 'Edit Weapons', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Delete Weapons', exact: true })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Delete Stolen property', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Delete rifle', exact: true })).toBeVisible();
  await expectNoSeriousAxeFindings(page, 'prohibited_list_view');
  await shot(page, 'prohibited_list_desktop');

  await page.setViewportSize({ width: 320, height: 800 });
  await expectStyled(page);
  const wide = () => page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth);
  expect(await wide()).toBe(false);
  await expectNoSeriousAxeFindings(page, 'prohibited_list_320');
  await page.getByRole('button', { name: 'Add a word', exact: true }).click();
  const dialog = page.getByRole('dialog', { name: 'Add a word' });
  await expect(dialog).toBeVisible();
  expect(await dialog.evaluate((el) => {
    const box = el.getBoundingClientRect();
    return box.left >= 0 && box.right <= window.innerWidth && el.scrollWidth <= el.clientWidth;
  })).toBe(true);
  expect(await wide()).toBe(false);
  await shot(page, 'prohibited_list_320');
});

test('S-E4: Add a word, by keyboard: refused under its field, Escape closes, then one POST puts it in its category; axe', async ({ page }) => {
  await signIn(page);
  await open(page, PAGE);
  const writes = writesOf(page);
  const add = page.getByRole('button', { name: 'Add a word', exact: true });
  await add.focus();
  await page.keyboard.press('Enter');
  const dialog = page.getByRole('dialog', { name: 'Add a word' });
  await expect(dialog).toBeVisible();
  const word = dialog.getByLabel('Word or phrase', { exact: true });
  await expect(word).toBeFocused();
  await expectNoSeriousAxeFindings(page, 'prohibited_list_add');

  await word.fill('RIFLE!');
  await dialog.getByLabel('Outcome', { exact: true }).selectOption({ label: 'Hold' });
  // Enter in the field sends the form.
  await word.press('Enter');
  await expect(page.locator('#pl-term-text-error')).toHaveText(REPEATED);
  await expect(word).toHaveAttribute('aria-invalid', 'true');
  await expect(word).toBeFocused();
  await expect(page.locator('#pl-term-error')).toHaveText(NOT_SAVED);
  await expectNoSeriousAxeFindings(page, 'prohibited_list_add_error');
  await shot(page, 'prohibited_list_add_error');

  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(add).toBeFocused();
  expect(linesOf(writes)).toEqual([`POST ${API}`]);

  // The form opens empty again, with no old error.
  await add.click();
  await expect(word).toHaveValue('');
  await expect(word).not.toHaveAttribute('aria-invalid', 'true');
  await expect(page.locator('#pl-term-error')).toHaveText('');
  await word.fill('Invented-Item');
  await dialog.getByLabel('Category', { exact: true }).selectOption({ label: 'Weapons' });
  await word.press('Enter');
  await expect(live(page)).toHaveText(ADDED);
  expect(linesOf(writes)).toEqual([`POST ${API}`, `POST ${API}`]);
  const category = await categoryNamed(page, 'Weapons').getAttribute('data-id');
  expect(writes[1].postDataJSON()).toEqual({ kind: 'term', text: 'Invented-Item', categoryId: category, outcome: null });
  await expect(categoryNamed(page, 'Weapons').locator('tbody tr', { hasText: 'Invented-Item' }).locator('.pl-outcome'))
    .toHaveText('Block from its category');
  // The note is said once: a reload says nothing.
  await page.reload();
  await expectStyled(page);
  await page.waitForTimeout(200);
  await expect(live(page)).toHaveText('');
});

test('S-E4: Edit sends one PATCH with If-Match; an open page left behind is told so and changes nothing', async ({ page, context }) => {
  await signIn(page);
  await open(page, PAGE);
  const behind = await context.newPage();
  await answerCloudflare(behind, { token: PASS_TOKEN });
  await open(behind, PAGE);

  const id = await wordRow(page, 'rifle').getAttribute('data-id');
  const writes = writesOf(page);
  await page.getByRole('button', { name: 'Edit rifle', exact: true }).click();
  const dialog = page.getByRole('dialog', { name: 'Edit a word' });
  await expect(dialog.getByLabel('Word or phrase', { exact: true })).toHaveValue('rifle');
  await expect(dialog.getByLabel('Outcome', { exact: true })).toHaveValue('hold');
  await dialog.getByLabel('Outcome', { exact: true }).selectOption({ label: 'Block' });
  await dialog.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(live(page)).toHaveText(SAVED);
  expect(linesOf(writes)).toEqual([`PATCH ${API}/${id}`]);
  expect((await writes[0].allHeaders())['if-match']).toMatch(EDIT_TOKEN);
  await expect(wordRow(page, 'rifle').locator('.pl-outcome')).toHaveText('Block');

  // The page opened before the save holds the old token: nothing is overwritten, and it says why.
  await behind.getByRole('button', { name: 'Edit rifle', exact: true }).click();
  const stale = behind.getByRole('dialog', { name: 'Edit a word' });
  await stale.getByLabel('Word or phrase', { exact: true }).fill('something else');
  await stale.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(behind.locator('#pl-term-error')).toHaveText(CONFLICT);
  await expect(stale).toBeVisible();
  await page.reload();
  await expect(wordRow(page, 'rifle')).toHaveCount(1);
  await expect(wordRow(page, 'something else')).toHaveCount(0);
  await behind.close();
});

test('S-E4: a category: added with its outcome; the one for pictures set to Hold says clear nudity is held; axe', async ({ page }) => {
  await signIn(page);
  await open(page, PAGE);
  const writes = writesOf(page);
  await page.getByRole('button', { name: 'Add a category', exact: true }).click();
  const adding = page.getByRole('dialog', { name: 'Add a category' });
  await expect(adding.getByLabel('Name', { exact: true })).toBeFocused();
  await expectNoSeriousAxeFindings(page, 'prohibited_list_add_category');
  await adding.getByLabel('Name', { exact: true }).fill('Invented things');
  await adding.getByLabel('Outcome', { exact: true }).selectOption({ label: 'Block' });
  await adding.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(live(page)).toHaveText(ADDED);
  expect(writes[0].postDataJSON()).toEqual({ kind: 'category', text: 'Invented things', outcome: 'block' });
  const added = categoryNamed(page, 'Invented things');
  await expect(added.locator('.badge')).toHaveText('Block');
  await expect(added).toContainText('No words.');
  await expect(added.locator('.pl-photos')).toHaveCount(0);

  await page.getByRole('button', { name: `Edit ${PICTURES}`, exact: true }).click();
  const editing = page.getByRole('dialog', { name: 'Edit a category' });
  await expect(editing.getByLabel('Name', { exact: true })).toHaveValue(PICTURES);
  await editing.getByLabel('Outcome', { exact: true }).selectOption({ label: 'Hold' });
  await editing.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(live(page)).toHaveText(SAVED);
  await expect(categoryNamed(page, PICTURES).locator('.badge')).toHaveText('Hold');
  await expect(categoryNamed(page, PICTURES).locator('.pl-photos')).toHaveText(NUDITY_HELD);
  expect(writes).toHaveLength(2);
});

test('S-E4: Delete asks the server, then you: Escape keeps the word, one DELETE with the token in its header; a category with words stays; axe', async ({ page }) => {
  await signIn(page);
  await open(page, PAGE);
  const id = await wordRow(page, 'rifle').getAttribute('data-id');
  const writes = writesOf(page);
  const remove = page.getByRole('button', { name: 'Delete rifle', exact: true });
  await remove.click();
  const dialog = page.getByRole('dialog', { name: 'Delete this from the list?' });
  await expect(dialog).toBeVisible();
  await expect(dialog.locator('#pl-delete-text')).toHaveText('rifle');
  await expect(dialog.getByRole('button', { name: 'Cancel', exact: true })).toBeFocused();
  await expectNoSeriousAxeFindings(page, 'prohibited_list_delete');
  await shot(page, 'prohibited_list_delete');
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(remove).toBeFocused();
  expect(linesOf(writes)).toEqual([`POST ${API}/${id}/delete-intent`]);

  await remove.click();
  await dialog.getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(live(page)).toHaveText(DELETED);
  expect(linesOf(writes).slice(1)).toEqual([`POST ${API}/${id}/delete-intent`, `DELETE ${API}/${id}`]);
  expect((await writes[2].allHeaders())['x-admin-confirm-token']).toBeTruthy();
  expect(new URL(writes[2].url()).search).toBe('');
  await expect(wordRow(page, 'rifle')).toHaveCount(0);

  await page.getByRole('button', { name: 'Delete Stolen property', exact: true }).click();
  await expect(live(page)).toHaveText(HAS_WORDS);
  await expect(dialog).toBeHidden();
  await expect(categoryNamed(page, 'Stolen property')).toHaveCount(1);
});

test('S-E4: the note said after a change moves nothing: the page stays put, at full width and at 320 px', async ({ page }) => {
  await signIn(page);
  // As field-checks.spec.ts: the page's clock holds still, so the note waits until it is let go.
  await page.clock.install();
  await page.clock.pauseAt(Date.now() + 1_000);
  for (const width of [1280, 320]) {
    await page.setViewportSize({ width, height: 900 });
    await open(page, PAGE);
    await page.getByRole('button', { name: 'Add a word', exact: true }).click();
    const dialog = page.getByRole('dialog', { name: 'Add a word' });
    await dialog.getByLabel('Word or phrase', { exact: true }).fill(`invented item ${width}`);
    await dialog.getByLabel('Outcome', { exact: true }).selectOption({ label: 'Hold' });
    const loaded = page.waitForEvent('load');
    await dialog.getByRole('button', { name: 'Save', exact: true }).click();
    await loaded;
    await expectStyled(page);
    await expect(live(page)).toHaveText('');

    const where = async () => ({
      root: await page.locator('#pl-root').evaluate((el) => el.getBoundingClientRect().top + window.scrollY),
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

test('the prohibited list\'s reset script works on this run\'s own database only', async () => {
  for (const db of ['', null, 42, 'dealoware.db', path.join(__dirname, 'e2e.db')]) {
    const run = runRowsScript({ db });
    expect(run.status, `db = ${JSON.stringify(db)}`).toBe(1);
    expect(run.stderr).toContain('database of a browser-test run');
  }
});

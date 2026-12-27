import { test, expect, type Page, type Locator, type Request } from '@playwright/test';
import { expectNoSeriousAxeFindings } from './axe';
import { authenticatorCode, seedOwner, type Owner } from '../sign-in/owner';
import { answerCloudflare } from '../signed-out/cloudflare';

/**
 * S-E2 Default strategies (T63c; A8, E5.9; task document 2.5 and T63-18), against the real app
 * and its API, signed in through the real pages. Start it with e2e/console/run.sh.
 *
 * What the server writes into the page, and every rule of the writes, is proven by the .NET
 * tests (AdminPlatformDefaultsTests, PlatformDefaultTextsTests, DefaultStrategyMigrationTests);
 * these prove what the browser adds: the page from the nav, in its policy, with the five
 * built-ins the seed wrote; Add, its one POST and "Default strategy added."; a row's Edit with
 * the server's sentence under the field, then its one PATCH with If-Match and "Changes saved.";
 * "Use for its type" and its one PATCH; the delete dialog and its one DELETE; axe on the view,
 * the create form, the error state, the saved state and the dialog; and 320 px; the note said
 * after a change moving nothing below it, a one-line note in the middle of its banner. Each test leaves the built-ins in use and deletes what it added, so the suites
 * after this one find the seeded rows.
 */

const ORIGIN = 'https://admin.core.dealoware.com';
const SIGN_IN = '/admin/sign-in';
const CODE = '/admin/sign-in/code';
const PAGE = '/admin/settings/default-strategies';
const API = '/admin/api/platform-defaults';
const PASS_TOKEN = process.env.CONSOLE_E2E_TURNSTILE_TOKEN ?? '';
const ARTIFACTS = process.env.CONSOLE_E2E_ARTIFACTS;

const SERVICE_BUILT_IN = '5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101200';
const BUILT_IN_NAMES = [
  'Platform default: a sale',
  'Platform default: a rental',
  'Platform default: a service',
  'Platform default: an exchange',
  'Platform default: a general trade',
];
const TYPE_HEADINGS = ['Sale', 'Rental', 'Service', 'Exchange', 'Every other trade'];
const MUST_END = 'A platform default strategy must end: give its end time in minutes.';
const ADDED = 'Default strategy added. It is not in use until you choose it.';
const CHOSEN = 'This default is now in use for its type.';
const DELETED = 'Default strategy deleted.';
const NOT_SAVED = 'Your changes were not saved. Check the fields marked.';
const SAVED = 'Changes saved.';

let owner: Owner;
let cspMessages: string[] = [];
let pageErrors: string[] = [];
/** What the test under way must undo; the hook after it does so. */
let putBack: ((tab: Page) => Promise<void>) | undefined;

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

const live = (page: Page) => page.locator('#console-status');
const recordNamed = (page: Page, name: string): Locator =>
  page.locator('.pd-record', { has: page.locator('h3.pd-name', { hasText: name }) });

/** The page's API with its own tokens, as the page sends them. */
async function headers(page: Page, extra: Record<string, string> = {}): Promise<Record<string, string>> {
  const csrf = await page.locator('meta[name="dw-csrf"]').getAttribute('content');
  return { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf ?? '', Origin: ORIGIN, ...extra };
}

/**
 * Puts the seeded state back: the service built-in in use, and every row this run added
 * (its names start with the prefix) deleted, through the API with the page's tokens.
 */
async function putTheRowsBack(page: Page, prefix: string): Promise<void> {
  await page.goto(PAGE);
  const builtIn = await page.request.get(`${API}/${SERVICE_BUILT_IN}`);
  expect(builtIn.status()).toBe(200);
  if (!(await builtIn.json()).inUse) {
    const chosen = await page.request.patch(`${API}/${SERVICE_BUILT_IN}`, {
      headers: await headers(page, { 'If-Match': builtIn.headers()['etag'] }),
      data: { inUse: true },
    });
    expect(chosen.status()).toBe(200);
  }

  const list = await page.request.get(API);
  for (const item of (await list.json()).items as { id: string; name: string | null }[]) {
    if (!item.name?.startsWith(prefix)) continue;
    const intent = await page.request.post(`${API}/${item.id}/delete-intent`, { headers: await headers(page) });
    expect(intent.status()).toBe(200);
    const gone = await page.request.delete(`${API}/${item.id}`, {
      headers: await headers(page, { 'X-Admin-Confirm-Token': (await intent.json()).confirmToken }),
    });
    expect(gone.status()).toBe(204);
  }
}

/** Collects a tab's content-security-policy messages and page errors, which the last hook judges. */
function watch(tab: Page): void {
  tab.on('console', (message) => {
    const text = message.text();
    if (!/content[- ]security[- ]policy/i.test(text)) return;
    if (text.includes('/favicon.ico')) return;
    const path = new URL(tab.url()).pathname;
    if (path.startsWith('/admin/api/') || path.startsWith('/admin/assets/')) return;
    cspMessages.push(text);
  });
  tab.on('pageerror', (error) => pageErrors.push(error.message));
}

test.beforeEach(async ({ page }) => {
  owner = seedOwner({ enrolled: true });
  cspMessages = [];
  pageErrors = [];
  putBack = undefined;
  watch(page);
  await answerCloudflare(page, { token: PASS_TOKEN });
});

// Here and not in a "finally" of the test: an error of the clean-up there takes the place of the
// test's own, and after a time-out it only says that the page has been closed. In a tab of its own,
// so that a test which waited too long is still seen waiting at its own line. Each failure is reported.
test.afterEach(async ({ page }) => {
  if (!putBack) return;
  const tab = await page.context().newPage();
  watch(tab);
  await putBack(tab);
});

test.afterEach(() => {
  expect(cspMessages).toEqual([]);
  expect(pageErrors).toEqual([]);
});

test('S-E2 from the nav after Engine settings: a section per type, the five built-ins in use; axe; 320 px', async ({ page }) => {
  await signIn(page);
  const nav = page.getByRole('navigation', { name: 'Admin' });
  const labels = await nav.getByRole('link').allTextContents();
  expect(labels.indexOf('Default strategies')).toBe(labels.indexOf('Engine settings') + 1);
  await nav.getByRole('link', { name: 'Default strategies', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + PAGE);
  await expectStyled(page);
  await expect(page).toHaveTitle('Default strategies · Dealoware admin');
  await expect(page.locator('h1')).toHaveText('Default strategies');
  await expect(nav.locator('[aria-current="page"]')).toHaveText('Default strategies');

  await expect(page.locator('.pd-type > h2')).toHaveText(TYPE_HEADINGS);
  for (const name of BUILT_IN_NAMES) {
    const record = recordNamed(page, name);
    await expect(record.locator('.badges')).toContainText('In use');
    await expect(record.locator('.badges')).toContainText('Built in');
    await expect(record.getByRole('button', { name: `Edit ${name}`, exact: true })).toBeVisible();
    // The row in use offers no Use and no Delete.
    await expect(record.locator('.pd-use')).toHaveCount(0);
    await expect(record.locator('.pd-delete')).toHaveCount(0);
  }
  await expect(page.getByRole('button', { name: 'Add a default strategy', exact: true })).toBeVisible();
  await expectNoSeriousAxeFindings(page, 'default_strategies_view');
  await shot(page, 'default_strategies_desktop');

  await page.setViewportSize({ width: 320, height: 800 });
  await expectStyled(page);
  const wide = () => page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth);
  expect(await wide()).toBe(false);
  await page.getByRole('button', { name: 'Add a default strategy', exact: true }).click();
  expect(await wide()).toBe(false);
  await expectNoSeriousAxeFindings(page, 'default_strategies_320');
  await shot(page, 'default_strategies_320');
});

test('S-E2: Add a service default; its end time refused under the field, then a change saved; Use it, then the built-in again; Delete it in the dialog; axe on each state', async ({ page }) => {
  // Base 36: no run of ten digits, which the name's contact-details rule would read as a phone number.
  const prefix = `e2e ${engine()} ${Date.now().toString(36)}`;
  const first = `${prefix} service`;
  const name = `${prefix} service, renamed`;
  await signIn(page);
  await page.goto(PAGE);
  await expectStyled(page);
  putBack = (tab) => putTheRowsBack(tab, prefix);

  // Add: one POST, then the page loads itself anew and says so.
  const posts: unknown[] = [];
  page.on('request', (r) => {
    if (r.method() === 'POST' && new URL(r.url()).pathname === API) posts.push(r.postDataJSON());
  });
  const open = page.getByRole('button', { name: 'Add a default strategy', exact: true });
  await open.click();
  await expect(open).toHaveAttribute('aria-expanded', 'true');
  const form = page.locator('#pd-new-form');
  await expect(form.getByLabel('Type', { exact: true })).toBeFocused();
  await form.getByLabel('Type', { exact: true }).selectOption('service');
  await form.getByLabel('Name', { exact: true }).fill(first);
  await form.getByLabel('Guidance', { exact: true }).fill('Agree the scope first, then the price, one point at a time.');
  await expect(form.getByLabel('Ends after', { exact: true })).toHaveValue('20160');
  await expectNoSeriousAxeFindings(page, 'default_strategies_create');
  await form.getByRole('button', { name: 'Add', exact: true }).click();
  await expect(live(page)).toHaveText(ADDED);
  expect(posts).toHaveLength(1);
  expect(posts[0]).toMatchObject({ type: 'service', name: first, guardrails: { endsAfterMinutes: 20160, stricterAfterDeal: false } });

  const added = recordNamed(page, first);
  await expect(added.locator('.badges')).toHaveText('Not in use');

  // Edit: an end time of 0 is refused, the server's sentence under the field, the focus on it.
  await added.getByRole('button', { name: `Edit ${first}`, exact: true }).click();
  const minutes = added.getByLabel('Ends after', { exact: true });
  await minutes.fill('0');
  await added.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(added.locator('.field-error').filter({ hasText: MUST_END })).toBeVisible();
  await expect(minutes).toHaveAttribute('aria-invalid', 'true');
  await expect(minutes).toBeFocused();
  await expect(live(page)).toHaveText(NOT_SAVED);
  await expectNoSeriousAxeFindings(page, 'default_strategies_error');
  await shot(page, 'default_strategies_error');
  await added.getByRole('button', { name: 'Cancel', exact: true }).click();

  // Edit again: a new name and a day's end time; one PATCH of every field with the row's
  // edit token, then the page loads itself anew and says so.
  const etag = await added.getAttribute('data-etag');
  expect(etag).toBeTruthy();
  const edits: { body: unknown; request: Request }[] = [];
  page.on('request', (r) => {
    if (r.method() === 'PATCH') edits.push({ body: r.postDataJSON(), request: r });
  });
  await added.getByRole('button', { name: `Edit ${first}`, exact: true }).click();
  await added.getByLabel('Name', { exact: true }).fill(name);
  await added.getByLabel('Ends after', { exact: true }).fill('1440');
  await added.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(live(page)).toHaveText(SAVED);
  expect(edits).toHaveLength(1);
  expect((await edits[0].request.allHeaders())['if-match']).toBe(etag);
  expect(edits[0].body).toMatchObject({
    name,
    guardrails: { endsAfterMinutes: 1440, acceptedTerms: [], stricterAfterDeal: false },
  });
  expect(edits[0].body).not.toHaveProperty('inUse');
  expect(edits[0].body).not.toHaveProperty('type');
  const record = recordNamed(page, name);
  await expect(record.locator('h3.pd-name')).toHaveText(name);
  await expect(record.locator('dd').filter({ hasText: '1,440 minutes (1 day)' })).toHaveCount(1);
  await expect(record.locator('.pd-form')).toBeHidden();
  await expectNoSeriousAxeFindings(page, 'default_strategies_saved');

  // Use it: one PATCH {"inUse": true}; it is now the service's, the built-in offers Use and Delete.
  const patches: unknown[] = [];
  page.on('request', (r) => {
    if (r.method() === 'PATCH') patches.push(r.postDataJSON());
  });
  await record.getByRole('button', { name: `Use for its type ${name}`, exact: true }).click();
  await expect(live(page)).toHaveText(CHOSEN);
  expect(patches).toEqual([{ inUse: true }]);
  await expect(recordNamed(page, name).locator('.badges')).toHaveText('In use');
  const builtIn = recordNamed(page, 'Platform default: a service');
  await expect(builtIn.locator('.badges')).toContainText('Not in use');
  // The live region still says CHOSEN from the first Use, so that sentence alone does not show
  // that this Use's page has come. Wait for the page's load, then for its own note: the script
  // says it 50 ms after it runs, and its banner pushes every row down. A click in between can
  // press on the Delete button and let go on the row's details, and nothing opens.
  const loaded = page.waitForEvent('load');
  await builtIn.getByRole('button', { name: 'Use for its type Platform default: a service', exact: true }).click();
  await loaded;
  await expect(live(page)).toHaveText(CHOSEN);
  await expect(recordNamed(page, 'Platform default: a service').locator('.badges')).toContainText('In use');

  // Delete it: the server asks first, then the dialog; Cancel keeps it, Delete sends one DELETE.
  const remove = recordNamed(page, name).getByRole('button', { name: `Delete ${name}`, exact: true });
  await remove.click();
  const dialog = page.getByRole('dialog', { name: 'Delete this default strategy?' });
  await expect(dialog).toBeVisible();
  await expect(dialog.locator('#pd-delete-name')).toHaveText(name);
  await expect(dialog.getByRole('button', { name: 'Cancel', exact: true })).toBeFocused();
  await expectNoSeriousAxeFindings(page, 'default_strategies_delete');
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(remove).toBeFocused();

  const deletes: string[] = [];
  page.on('request', (r) => {
    if (r.method() === 'DELETE') deletes.push(new URL(r.url()).pathname);
  });
  await remove.click();
  await expect(dialog).toBeVisible();
  await dialog.getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(live(page)).toHaveText(DELETED);
  expect(deletes).toHaveLength(1);
  await expect(recordNamed(page, name)).toHaveCount(0);
});

test('S-E2: the note said after a change moves nothing: the list stays put, at full width and at 320 px; a one-line note sits in the middle of its banner', async ({ page }) => {
  const prefix = `e2e ${engine()} ${Date.now().toString(36)} still`;
  await signIn(page);
  // The page's clock holds still, so the note (said 50 ms after the page has loaded anew) waits
  // until it is let go. A second ahead: the test runner's clock can be a few milliseconds behind
  // the page's, and pausing at an earlier time fails ("Cannot fast-forward to the past").
  await page.clock.install();
  await page.clock.pauseAt(Date.now() + 1_000);
  putBack = async (tab) => {
    await page.clock.resume();
    await putTheRowsBack(tab, prefix);
  };

  // "Default strategy added. ..." is the longest note: one line at full width, two at 320 px.
  for (const width of [1280, 320]) {
    const name = `${prefix} ${width}`;
    await page.setViewportSize({ width, height: 900 });
    await page.goto(PAGE);
    await expectStyled(page);
    await page.getByRole('button', { name: 'Add a default strategy', exact: true }).click();
    const form = page.locator('#pd-new-form');
    await form.getByLabel('Type', { exact: true }).selectOption('exchange');
    await form.getByLabel('Name', { exact: true }).fill(name);
    await form.getByLabel('Guidance', { exact: true }).fill('Agree what is given for what, one item at a time.');
    const loaded = page.waitForEvent('load');
    await form.getByRole('button', { name: 'Add', exact: true }).click();
    await loaded;
    await expectStyled(page);
    await expect(recordNamed(page, name)).toHaveCount(1);
    await expect(live(page)).toHaveText('');

    // Tops in the page, not on the screen: a scroll the browser makes to keep what is in view
    // in place would hide a move.
    const where = async () => ({
      list: await page.locator('#pd-root').evaluate((el) => el.getBoundingClientRect().top + window.scrollY),
      row: await recordNamed(page, name).evaluate((el) => el.getBoundingClientRect().top + window.scrollY),
      live: await live(page).evaluate((el) => el.getBoundingClientRect().height),
    });
    const before = await where();
    await page.clock.runFor(100);
    await expect(live(page)).toHaveText(ADDED);
    const after = await where();
    expect(Math.abs(after.list - before.list)).toBeLessThanOrEqual(1);
    expect(Math.abs(after.row - before.row)).toBeLessThanOrEqual(1);
    // The space kept is the banner's own: the same height empty and full.
    expect(Math.abs(after.live - before.live)).toBeLessThanOrEqual(1);
    expect(before.live).toBeGreaterThan(0);

    // A Save loads the page anew too and says "Changes saved.", one line at every width:
    // nothing moves, and the line sits in the middle of the banner (of the two lines kept at
    // 320 px), not on its top line.
    const row = recordNamed(page, name);
    await row.getByRole('button', { name: `Edit ${name}`, exact: true }).click();
    await row.getByLabel('Ends after', { exact: true }).fill('1440');
    const saved = page.waitForEvent('load');
    await row.getByRole('button', { name: 'Save', exact: true }).click();
    await saved;
    await expectStyled(page);
    await expect(live(page)).toHaveText('');
    const beforeSave = await where();
    await page.clock.runFor(100);
    await expect(live(page)).toHaveText(SAVED);
    const afterSave = await where();
    expect(Math.abs(afterSave.list - beforeSave.list)).toBeLessThanOrEqual(1);
    expect(Math.abs(afterSave.row - beforeSave.row)).toBeLessThanOrEqual(1);
    expect(Math.abs(afterSave.live - beforeSave.live)).toBeLessThanOrEqual(1);
    expect(Math.abs(afterSave.live - after.live)).toBeLessThanOrEqual(1);
    const gaps = await live(page).evaluate((el) => {
      const box = el.getBoundingClientRect();
      const range = document.createRange();
      range.selectNodeContents(el);
      const text = range.getBoundingClientRect();
      return { above: text.top - box.top, below: box.bottom - text.bottom };
    });
    expect(Math.abs(gaps.above - gaps.below)).toBeLessThanOrEqual(2);
  }
});

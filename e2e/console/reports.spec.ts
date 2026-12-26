import { test, expect, type Locator, type Page, type Request } from '@playwright/test';
import { expectNoSeriousAxeFindings } from './axe';
import { seedEntities, type ReportsSeeded } from './entities';
import { authenticatorCode, seedOwner, type Owner } from '../sign-in/owner';
import { answerCloudflare } from '../signed-out/cloudflare';

/**
 * S-F1 Reports (T24; A3, ADM-2, ADM-4; task document 4.3 and T24-35), against the real app and its
 * API, signed in through the real pages, over the entities and the reports seed_entities.py writes
 * (REPORT ROWS). Start it with e2e/console/run.sh.
 *
 * What the server writes into the page, and every rule of the three actions, is proven by the .NET
 * tests (AdminReportsPageTests, AdminReportQueueTests, AdminReportRemovalTests); these prove what
 * the browser adds: the buttons and their dialogs, each action's one POST with the report's edit
 * token, the sentence under the reason box, the removal's numbers and its token in a header only, a
 * conflict shown with Reload, a removal whose numbers changed, the note said after an action, the
 * filter and the pages, the keyboard alone, axe on the page and each dialog, and 320 px.
 */

const ORIGIN = 'https://admin.core.dealoware.com';
const SIGN_IN = '/admin/sign-in';
const CODE = '/admin/sign-in/code';
const REPORTS = '/admin/reports';
const API = '/admin/api/reports';
const PASS_TOKEN = process.env.CONSOLE_E2E_TURNSTILE_TOKEN ?? '';
const ARTIFACTS = process.env.CONSOLE_E2E_ARTIFACTS;

const NOTE = 'The person will read this. Do not say who reported it, and do not write names, emails or phone numbers.';
const WRITE_A_REASON = 'Write a reason.';
const DECIDED = 'This report is already decided. Nothing was changed.';
const REVIEW = 'Something about this listing changed, or this took more than five minutes. Nothing was removed. Check the numbers again, then remove it.';
const PAGE_TOO_OLD = "That didn't go through, and nothing was changed. Reload the page and try again.";
const UNCLEAR = "We couldn't confirm this. Reload the page to see whether it went through.";
const SESSION_ENDED = 'Your session has ended. Sign in again to continue.';

type Key = keyof ReportsSeeded['reports'];
const OLDEST_FIRST: Key[] = ['bicycle', 'bicycle-again', 'eli', 'alex', 'camera', 'lamp', 'casey'];

let owner: Owner;
let seeded: ReportsSeeded;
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

async function open(page: Page, address = REPORTS): Promise<void> {
  await page.goto(address);
  await expectStyled(page);
}

const live = (page: Page) => page.locator('#console-status');
const record = (page: Page, key: Key): Locator => page.locator(`#report-${seeded.reports[key]}`);
const button = (page: Page, key: Key, name: 'Dismiss' | 'Remove listing' | 'Suspend participant'): Locator =>
  record(page, key).getByRole('button', { name: new RegExp(`^${name} \\(`) });
const dialogOf = (page: Page, name: 'dismiss' | 'suspend' | 'remove'): Locator => page.locator(`#report-${name}-dialog`);
const detail = (row: Locator, term: string): Locator =>
  row.locator('.detail', { has: row.page().locator('dt', { hasText: new RegExp(`^${term}$`) }) }).locator('dd');

/** The reports on the page, as keys, in order. */
async function shown(page: Page): Promise<string[]> {
  const ids = await page.locator('.report-record').evaluateAll((rows) => rows.map((row) => row.id.replace('report-', '')));
  return ids.map((id) => OLDEST_FIRST.find((key) => seeded.reports[key] === id) ?? id);
}

/** Every POST to the queue's API the page sends, from here on. */
function postsOf(page: Page): Request[] {
  const sent: Request[] = [];
  page.on('request', (r) => {
    if (r.method() === 'POST' && new URL(r.url()).pathname.startsWith(API)) sent.push(r);
  });
  return sent;
}

/** Holds every POST to the queue's API until released, so the page can be read while its request is out. */
async function holdPosts(page: Page): Promise<() => void> {
  let release!: () => void;
  const gate = new Promise<void>((resolve) => { release = resolve; });
  await page.route((url) => url.pathname.startsWith(API), async (route) => {
    await gate;
    await route.continue();
  });
  return release;
}

/** The console's API with the page's own tokens, as another tab of the operator would use it. */
async function send(page: Page, method: 'POST' | 'PATCH', path: string, etag: string, data?: object): Promise<void> {
  const csrf = await page.locator('meta[name="dw-csrf"]').getAttribute('content');
  const reply = await page.request.fetch(path, {
    method,
    headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf ?? '', Origin: ORIGIN, 'If-Match': etag },
    ...(data ? { data } : {}),
  });
  expect(reply.status(), `${method} ${path}: ${await reply.text()}`).toBe(200);
}

async function etagOf(page: Page, path: string): Promise<string> {
  const reply = await page.request.get(path);
  expect(reply.status(), path).toBe(200);
  return reply.headers()['etag'];
}

test.beforeEach(async ({ page }) => {
  seeded = seedEntities({ reports: true }) as ReportsSeeded;
  owner = seedOwner({ enrolled: true });
  cspMessages = [];
  pageErrors = [];
  page.on('console', (message) => {
    const text = message.text();
    if (!/content[- ]security[- ]policy/i.test(text)) return;
    if (text.includes('/favicon.ico')) return;
    const path = new URL(page.url()).pathname;
    if (path.startsWith('/admin/api/') || path.startsWith('/admin/assets/')) return;
    cspMessages.push(text);
  });
  page.on('pageerror', (error) => pageErrors.push(error.message));
  await answerCloudflare(page, { token: PASS_TOKEN });
});

test.afterEach(() => {
  expect(cspMessages).toEqual([]);
  expect(pageErrors).toEqual([]);
});

// The suites after this one start from the rows without the reports.
test.afterAll(() => {
  seedEntities();
});

test('S-F1 from the nav after Offers: the open reports, oldest first, each with what it is about and its buttons; axe; at 320 px nothing scrolls sideways', async ({ page }) => {
  test.setTimeout(60_000);
  await signIn(page);
  const nav = page.getByRole('navigation', { name: 'Admin' });
  const labels = await nav.getByRole('link').allTextContents();
  expect(labels.indexOf('Reports')).toBe(labels.indexOf('Offers') + 1);
  await nav.getByRole('link', { name: 'Reports', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + REPORTS);
  await expectStyled(page);
  await expect(page).toHaveTitle('Reports · Dealoware admin');
  await expect(page.locator('h1')).toHaveText('Reports');
  await expect(nav.locator('[aria-current="page"]')).toHaveText('Reports');
  await expect(page.getByRole('checkbox', { name: 'Open', exact: true })).toBeChecked();
  await expect(page.locator('#list-range')).toHaveText('Showing 1–7 of 7');
  expect(await shown(page)).toEqual(OLDEST_FIRST);
  // Loaded, not moved to: nothing is said.
  await expect(live(page)).toHaveText('');

  // A listing's report: its words with their line break, the listing, its owner, who reported, and how many are open.
  const bicycle = record(page, 'bicycle');
  await expect(bicycle.getByRole('heading', { level: 2 })).toHaveText('Listing: Red bicycle');
  await expect(detail(bicycle, 'What the report says')).toHaveText(
    'The pictures are of another bicycle.\nThe same ones are on another site.', { useInnerText: true });
  await expect(detail(bicycle, 'Listing').getByRole('link')).toHaveAttribute('href', `/admin/artifacts/${seeded.artifacts['Red bicycle']}`);
  await expect(detail(bicycle, 'Owner').getByRole('link')).toHaveAttribute('href', `/admin/participants/${seeded.participants['Alex Rivera'].id}`);
  await expect(detail(bicycle, 'Reported by').getByRole('link')).toHaveText('Blair Chen');
  await expect(detail(bicycle, 'Open reports about this listing')).toHaveText('2');
  for (const name of ['Dismiss', 'Remove listing', 'Suspend participant'] as const) await expect(button(page, 'bicycle', name)).toBeVisible();
  // A person's report has no listing to remove; someone suspended is not suspended again, nor a removed listing removed.
  await expect(record(page, 'eli').getByRole('button')).toHaveCount(2);
  await expect(button(page, 'eli', 'Remove listing')).toHaveCount(0);
  await expect(record(page, 'casey').getByRole('button')).toHaveCount(1);
  await expect(button(page, 'lamp', 'Remove listing')).toHaveCount(0);
  await expect(button(page, 'lamp', 'Suspend participant')).toBeVisible();
  await expectNoSeriousAxeFindings(page, 'reports_view');
  await shot(page, 'reports_desktop');

  // The links open the records.
  await detail(bicycle, 'Owner').getByRole('link').click();
  await expect(page.locator('h1')).toBeVisible();
  await expect(page).toHaveURL(`${ORIGIN}/admin/participants/${seeded.participants['Alex Rivera'].id}`);
  await page.goBack();
  await expect(page).toHaveURL(ORIGIN + REPORTS);

  await page.setViewportSize({ width: 320, height: 900 });
  await open(page);
  const wide = () => page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth);
  expect(await wide()).toBe(false);
  for (const target of await page.locator('main button:visible, main select:visible').all()) {
    const box = await target.boundingBox();
    expect(Math.round(box!.height)).toBeGreaterThanOrEqual(24);
    expect(Math.round(box!.width)).toBeGreaterThanOrEqual(24);
  }
  await expectNoSeriousAxeFindings(page, 'reports_320');
  await shot(page, 'reports_320');
  await button(page, 'bicycle', 'Suspend participant').click();
  await expect(dialogOf(page, 'suspend')).toBeVisible();
  expect(await wide()).toBe(false);
  const box = await dialogOf(page, 'suspend').boundingBox();
  expect(box!.x).toBeGreaterThanOrEqual(0);
  expect(box!.x + box!.width).toBeLessThanOrEqual(320);
  await shot(page, 'reports_suspend_dialog_320');
});

test('Dismiss: the dialog names the report, Cancel has the focus, Escape and the backdrop change nothing; "Dismissing…" and one POST with the report\'s edit token; "Report dismissed."; the others stay', async ({ page }) => {
  test.setTimeout(60_000);
  await signIn(page);
  await open(page);
  const posts = postsOf(page);
  const opener = button(page, 'bicycle', 'Dismiss');
  const dialog = dialogOf(page, 'dismiss');

  await opener.click();
  await expect(dialog).toBeVisible();
  await expect(dialog).toHaveAccessibleName('Dismiss this report?');
  await expect(dialog).toHaveAccessibleDescription('Listing: Red bicycle Only this report is closed. Nothing changes for anyone, and nobody is told.');
  await expect(dialog.getByRole('button', { name: 'Cancel', exact: true })).toBeFocused();
  await expectNoSeriousAxeFindings(page, 'reports_dismiss_dialog');
  await shot(page, 'reports_dismiss_dialog');
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(opener).toBeFocused();
  await opener.click();
  await page.mouse.click(4, 4);
  await expect(dialog).toBeHidden();
  await opener.click();
  await dialog.getByRole('button', { name: 'Cancel', exact: true }).click();
  await expect(dialog).toBeHidden();
  await expect(opener).toBeFocused();
  expect(posts).toHaveLength(0);

  // One request, however often it is pressed; the dialog does not close while it is out.
  const etag = await record(page, 'bicycle').getAttribute('data-etag');
  await opener.click();
  const release = await holdPosts(page);
  await dialog.getByRole('button', { name: 'Dismiss report', exact: true }).dblclick();
  await expect(page.locator('#report-dismiss-confirm')).toHaveText('Dismissing…');
  await expect(page.locator('#report-dismiss-confirm')).toBeDisabled();
  await page.keyboard.press('Escape');
  await page.keyboard.press('Escape');
  await expect(dialog).toBeVisible();
  release();
  await expect(live(page)).toHaveText('Report dismissed.');
  expect(posts).toHaveLength(1);
  expect(posts[0].url()).toBe(`${ORIGIN}${API}/${seeded.reports.bicycle}/dismiss`);
  expect(posts[0].headers()['if-match']).toBe(etag);
  expect(posts[0].postData()).toBeNull();
  await expect(page.locator('#main')).toBeFocused();
  await expect(page).toHaveURL(ORIGIN + REPORTS);
  expect(await shown(page)).toEqual(OLDEST_FIRST.slice(1));
  // The other report about the same listing is still open, and is now the only one.
  await expect(detail(record(page, 'bicycle-again'), 'Open reports about this listing')).toHaveText('1');

  // Said once: a reload says nothing again.
  await page.unrouteAll({ behavior: 'wait' });
  await page.reload();
  await expectStyled(page);
  await page.waitForTimeout(300);
  await expect(live(page)).toHaveText('');
});

test('Suspend participant, from a listing\'s report: whom and what will happen; an empty reason refused under its box; one POST with the person and the reason; "Participant suspended."; the person\'s page shows why; axe on each state', async ({ page }) => {
  test.setTimeout(60_000);
  await signIn(page);
  await open(page);
  const posts = postsOf(page);
  const alex = seeded.participants['Alex Rivera'];
  const dialog = dialogOf(page, 'suspend');
  const reason = dialog.getByLabel('Reason for the suspension (required)', { exact: true });

  // About a person: only the reports about them are settled, so the listing's sentence is not there.
  await button(page, 'eli', 'Suspend participant').click();
  await expect(page.locator('#report-suspend-about')).toHaveText(`Eli Moreau (${seeded.participants['Eli Moreau'].sub})`);
  await expect(page.locator('#report-suspend-listing')).toBeHidden();
  await reason.fill('Typed about somebody else.');
  await page.keyboard.press('Escape');
  await expect(button(page, 'eli', 'Suspend participant')).toBeFocused();

  await button(page, 'bicycle', 'Suspend participant').click();
  await expect(dialog).toHaveAccessibleName('Suspend this participant?');
  await expect(page.locator('#report-suspend-about')).toHaveText(`Alex Rivera (${alex.sub})`);
  await expect(page.locator('#report-suspend-body')).toContainText(
    'They are signed out everywhere within a minute. Their listings leave search. Their negotiations stay open. Every open report about them is settled.');
  await expect(page.locator('#report-suspend-listing')).toHaveText('Every open report about this listing is settled too.');
  // Every dialog opens empty, on the box the operator must fill in, with its note.
  await expect(reason).toBeFocused();
  await expect(reason).toHaveValue('');
  await expect(reason).toHaveAccessibleDescription(NOTE);
  await expectNoSeriousAxeFindings(page, 'reports_suspend_dialog');
  await shot(page, 'reports_suspend_dialog');

  const confirm = dialog.getByRole('button', { name: 'Suspend participant', exact: true });
  await confirm.click();
  await expect(page.locator('#report-suspend-error')).toHaveText(WRITE_A_REASON);
  await expect(reason).toHaveAttribute('aria-invalid', 'true');
  await expect(reason).toBeFocused();
  await expect(reason).toHaveAccessibleDescription(`${NOTE} ${WRITE_A_REASON}`);
  await expectNoSeriousAxeFindings(page, 'reports_suspend_error');

  const why = 'Three listings copied from another site.';
  await reason.fill(why);
  await confirm.click();
  await expect(live(page)).toHaveText('Participant suspended.');
  expect(posts).toHaveLength(2);
  expect(posts[1].url()).toBe(`${ORIGIN}${API}/${seeded.reports.bicycle}/suspend`);
  expect(posts[1].postDataJSON()).toEqual({ reason: why, participantId: alex.sub });
  // Settled: those about the listing and the one about its owner. The lamp was theirs too, and stays open.
  expect(await shown(page)).toEqual(['eli', 'camera', 'lamp', 'casey']);
  await expect(detail(record(page, 'lamp'), 'Owner').locator('.badge')).toHaveText('Suspended');
  await expect(button(page, 'lamp', 'Suspend participant')).toHaveCount(0);

  await detail(record(page, 'lamp'), 'Owner').getByRole('link').click();
  await expect(page.locator('#suspension-reason')).toHaveText(why);

  // The decided ones, by the filter, with no button.
  await open(page, `${REPORTS}?status=suspended`);
  expect((await shown(page)).sort()).toEqual(['alex', 'bicycle', 'bicycle-again']);
  await expect(page.locator('.report-record').getByRole('button')).toHaveCount(0);
  await expect(record(page, 'alex').locator('.badges')).toHaveText('Participant suspended');
});

test('Remove listing: the server\'s numbers first; its token in a header, never in an address; "Listing removed."; the negotiations and offers are ended as it said', async ({ page }) => {
  test.setTimeout(60_000);
  await signIn(page);
  await open(page);
  const posts = postsOf(page);
  const dialog = dialogOf(page, 'remove');
  const opener = button(page, 'bicycle', 'Remove listing');

  const asked = page.waitForResponse((r) => r.url().endsWith('/removal-intent'));
  await opener.click();
  const intent = await (await asked).json() as { negotiationsEnded: number; offersCancelled: number; dealsKept: number; confirmToken: string };
  await expect(dialog).toBeVisible();
  await expect(dialog).toHaveAccessibleName('Remove this listing?');
  await expect(page.locator('#report-remove-about')).toHaveText('Listing: Red bicycle');
  expect(intent.negotiationsEnded).toBe(2);
  expect(intent.offersCancelled).toBeGreaterThan(1);
  await expect(page.locator('#report-remove-numbers li')).toHaveText([
    `Negotiations that end: ${intent.negotiationsEnded}`,
    `Open offers that are cancelled: ${intent.offersCancelled}`,
    `Deals that stay as they are: ${intent.dealsKept}`,
  ]);
  const reason = dialog.getByLabel('Reason for the removal (required)', { exact: true });
  await expect(reason).toBeFocused();
  await expect(reason).toHaveAccessibleDescription(NOTE);
  await expectNoSeriousAxeFindings(page, 'reports_remove_dialog');
  await shot(page, 'reports_remove_dialog');

  // Escape: nothing removed, and the intent's token goes with the dialog.
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(opener).toBeFocused();
  await opener.click();
  await expect(dialog).toBeVisible();
  expect(posts).toHaveLength(2);

  // An empty reason leaves the token good: the next press goes through.
  await dialog.getByRole('button', { name: 'Remove listing', exact: true }).click();
  await expect(page.locator('#report-remove-error')).toHaveText(WRITE_A_REASON);
  await expect(reason).toBeFocused();
  await reason.fill('The listing offers what is not there.');
  await dialog.getByRole('button', { name: 'Remove listing', exact: true }).click();
  await expect(live(page)).toHaveText('Listing removed.');
  expect(posts.map((r) => new URL(r.url()).pathname.split('/').pop())).toEqual(['removal-intent', 'removal-intent', 'remove', 'remove']);
  const sent = posts[3];
  expect(sent.postDataJSON()).toEqual({ reason: 'The listing offers what is not there.' });
  const token = (await sent.allHeaders())['x-admin-confirm-token'];
  expect(token).toMatch(/^[0-9a-f]{64}$/);
  expect(token).not.toBe(intent.confirmToken);
  for (const request of posts) expect(request.url()).not.toContain(token);
  expect(page.url()).toBe(ORIGIN + REPORTS);

  expect(await shown(page)).toEqual(['eli', 'alex', 'camera', 'lamp', 'casey']);
  await open(page, `/admin/negotiations/${seeded.negotiations.bicycle}`);
  // The record's own status; the listing's row beside it says Deleted.
  const status = page.locator('.details .detail', { has: page.locator('dt', { hasText: /^Status$/ }) }).locator('.badge');
  await expect(status).toHaveText('Closed');
  await open(page, `/admin/offers/${seeded.offers.terms}`);
  await expect(status).toHaveText('Cancelled');
});

test('A conflict: a report decided in another tab says so with Reload, which shows the queue as it is; a removal whose numbers changed shows the new ones, keeps the reason, and then goes through; axe', async ({ page }) => {
  test.setTimeout(60_000);
  await signIn(page);
  await open(page);

  // Dismissed in another tab, after this page was written.
  await send(page, 'POST', `${API}/${seeded.reports.eli}/dismiss`, await etagOf(page, `${API}/${seeded.reports.eli}`));
  await button(page, 'eli', 'Suspend participant').click();
  const suspend = dialogOf(page, 'suspend');
  await suspend.getByLabel('Reason for the suspension (required)', { exact: true }).fill('Asks for money first.');
  await suspend.getByRole('button', { name: 'Suspend participant', exact: true }).click();
  await expect(page.locator('#report-suspend-alert')).toHaveText(DECIDED);
  await expect(suspend.getByRole('button', { name: 'Suspend participant', exact: true })).toBeHidden();
  const reload = suspend.getByRole('button', { name: 'Reload', exact: true });
  await expect(reload).toBeFocused();
  await expectNoSeriousAxeFindings(page, 'reports_conflict');
  await shot(page, 'reports_conflict');
  await reload.click();
  await expect(record(page, 'eli')).toHaveCount(0);
  await expect(live(page)).toHaveText('');

  // The same at a removal's first step: the dialog opens with the sentence alone.
  await expectStyled(page);
  await send(page, 'POST', `${API}/${seeded.reports.camera}/dismiss`, await etagOf(page, `${API}/${seeded.reports.camera}`));
  await button(page, 'camera', 'Remove listing').click();
  const remove = dialogOf(page, 'remove');
  await expect(page.locator('#report-remove-alert')).toHaveText(DECIDED);
  await expect(page.locator('#report-remove-numbers')).toBeHidden();
  await expect(remove.getByRole('textbox')).toHaveCount(0);
  await expect(remove.getByRole('button', { name: 'Reload', exact: true })).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(remove).toBeHidden();
  await expect(button(page, 'camera', 'Remove listing')).toBeFocused();

  // One of the two negotiations is closed between the numbers and the removal.
  await button(page, 'bicycle', 'Remove listing').click();
  await expect(page.locator('#report-remove-negotiations')).toHaveText('2');
  const second = `/admin/api/negotiations/${seeded.negotiations['second-bicycle']}`;
  await send(page, 'PATCH', second, await etagOf(page, second), { status: 'Closed' });
  const reason = remove.getByRole('textbox');
  await reason.fill('The listing offers what is not there.');
  const confirm = remove.getByRole('button', { name: 'Remove listing', exact: true });
  await confirm.click();
  await expect(page.locator('#report-remove-alert')).toHaveText(REVIEW);
  await expect(page.locator('#report-remove-negotiations')).toHaveText('1');
  await expect(reason).toHaveValue('The listing offers what is not there.');
  await expect(confirm).toBeFocused();
  await expect(record(page, 'bicycle')).toHaveCount(1);
  await expectNoSeriousAxeFindings(page, 'reports_remove_review');
  await confirm.click();
  await expect(live(page)).toHaveText('Listing removed.');
  expect(await shown(page)).toEqual(['alex', 'lamp', 'casey']);
});

test('The session, the token and no answer: a 401 goes to sign-in with "session ended", and back here after it; a refused token and no answer say so, with Reload', async ({ page }) => {
  test.setTimeout(60_000);
  await signIn(page);
  const dialog = dialogOf(page, 'dismiss');
  const confirm = dialog.getByRole('button', { name: 'Dismiss report', exact: true });
  const reload = dialog.getByRole('button', { name: 'Reload', exact: true });

  await open(page);
  await page.route((url) => url.pathname.startsWith(API), (route) => route.abort('failed'));
  await button(page, 'eli', 'Dismiss').click();
  await confirm.click();
  await expect(page.locator('#report-dismiss-alert')).toHaveText(UNCLEAR);
  await expect(reload).toBeFocused();
  await expect(confirm).toBeHidden();
  await page.unrouteAll({ behavior: 'wait' });

  // The next dialog starts afresh: its action is back, its sentence gone.
  await page.keyboard.press('Escape');
  await page.route((url) => url.pathname.startsWith(API), (route) =>
    route.fulfill({ status: 403, contentType: 'application/json', body: JSON.stringify({ error: 'Forbidden' }) }));
  await button(page, 'eli', 'Dismiss').click();
  await expect(page.locator('#report-dismiss-alert')).toHaveText('');
  await confirm.click();
  await expect(page.locator('#report-dismiss-alert')).toHaveText(PAGE_TOO_OLD);
  await page.unrouteAll({ behavior: 'wait' });
  await answerCloudflare(page, { token: PASS_TOKEN });
  await reload.click();
  await expectStyled(page);
  await expect(record(page, 'eli')).toHaveCount(1);

  // The session is gone on the server, exactly as after its limit.
  const from = `${REPORTS}?status=open%2Cdismissed`;
  await open(page, from);
  owner = seedOwner({ enrolled: true });
  await button(page, 'eli', 'Dismiss').click();
  await confirm.click();
  await expect(page).toHaveURL(ORIGIN + SIGN_IN);
  await expect(page.locator('#form-status')).toHaveText(SESSION_ENDED);
  // Asked for again without a session, the queue is where sign-in leads back to, with its filter.
  await page.goto(from);
  await expect(page).toHaveURL(ORIGIN + SIGN_IN);
  await page.locator('#email').fill(owner.email);
  await page.locator('#password').fill(owner.password);
  await page.getByRole('button', { name: 'Continue', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + CODE, { timeout: 15_000 });
  await page.locator('#code').fill(authenticatorCode(owner.secret!));
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + from);
  await expect(page.getByRole('checkbox', { name: 'Dismissed', exact: true })).toBeChecked();
});

test('The filter and the pages: a box ticked asks at once and says the count; Next and Previous keep the filter; a report from the audit log is shown alone, whatever its state', async ({ page }) => {
  await signIn(page);
  await open(page);
  const openBox = page.getByRole('checkbox', { name: 'Open', exact: true });
  const dismissedBox = page.getByRole('checkbox', { name: 'Dismissed', exact: true });

  // The only ticked box is the default: unticked, it leads to the same page and stays ticked.
  await openBox.click();
  await expect(openBox).toBeChecked();
  await expect(openBox).toBeFocused();
  await expect(page).toHaveURL(ORIGIN + REPORTS);

  await dismissedBox.check();
  await expect(page).toHaveURL(`${ORIGIN}${REPORTS}?status=open%2Cdismissed`);
  await expect(dismissedBox).toBeFocused();
  await expect(live(page)).toHaveText('67 results');
  await expect(page.locator('#list-range')).toHaveText('Showing 1–50 of 67');
  await expectStyled(page);
  await openBox.uncheck();
  await expect(page).toHaveURL(`${ORIGIN}${REPORTS}?status=dismissed`);
  await expect(live(page)).toHaveText('60 results');
  await expect(page.locator('.report-record')).toHaveCount(50);
  await expect(page.locator('.report-record').getByRole('button')).toHaveCount(0);

  await expectStyled(page);
  await page.getByRole('link', { name: 'Next', exact: true }).click();
  await expect(page).toHaveURL(`${ORIGIN}${REPORTS}?status=dismissed&offset=50`);
  await expect(page.locator('.report-record')).toHaveCount(10);
  await expect(page.locator('#list-range')).toHaveText('Showing 51–60 of 60');
  await expectStyled(page);
  await page.getByRole('link', { name: 'Previous', exact: true }).click();
  await expect(page).toHaveURL(`${ORIGIN}${REPORTS}?status=dismissed`);

  // Nothing in this state: the words, and the way back.
  await open(page, `${REPORTS}?status=removed`);
  await expect(page.locator('#list-miss')).toHaveText('No results match these filters.');
  await expectNoSeriousAxeFindings(page, 'reports_no_results');
  await page.getByRole('link', { name: 'Clear filters', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + REPORTS);
  await expect(page.locator('#main')).toBeFocused();

  // An action's audit entry leads to its report, decided by now.
  await expectStyled(page);
  await button(page, 'casey', 'Dismiss').click();
  await dialogOf(page, 'dismiss').getByRole('button', { name: 'Dismiss report', exact: true }).click();
  await expect(live(page)).toHaveText('Report dismissed.');
  await open(page, '/admin/audit?entityType=Report');
  await page.getByRole('link', { name: seeded.reports.casey, exact: true }).first().click();
  await expect(page).toHaveURL(`${ORIGIN}${REPORTS}?report=${seeded.reports.casey}`);
  expect(await shown(page)).toEqual(['casey']);
  await expect(record(page, 'casey').locator('.badges')).toHaveText('Dismissed');
  await page.getByRole('link', { name: 'Show the open reports', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + REPORTS);
  await expect(page.locator('.report-record')).toHaveCount(6);
});

test('keyboard only: to a report\'s button, its dialog and round its controls, Escape back to the button; then a suspension from the box to the button to the note', async ({ page }) => {
  await signIn(page);
  await open(page);
  const opener = button(page, 'bicycle', 'Suspend participant');
  const dialog = dialogOf(page, 'suspend');
  const reason = dialog.getByRole('textbox');
  const confirm = dialog.getByRole('button', { name: 'Suspend participant', exact: true });
  const cancel = dialog.getByRole('button', { name: 'Cancel', exact: true });

  if (engine() !== 'webkit') {
    // From the first of the report's buttons to the last by Tab.
    await button(page, 'bicycle', 'Dismiss').focus();
    await page.keyboard.press('Tab');
    await expect(button(page, 'bicycle', 'Remove listing')).toBeFocused();
    await page.keyboard.press('Tab');
  } else {
    await opener.focus();
  }
  await expect(opener).toBeFocused();
  await expect.poll(() => opener.evaluate((el) => getComputedStyle(el).outlineStyle)).toBe('solid');
  await page.keyboard.press('Enter');
  await expect(reason).toBeFocused();
  if (engine() !== 'webkit') {
    // Round the dialog's controls, both ways, never out of it.
    for (const next of [confirm, cancel, reason]) {
      await page.keyboard.press('Tab');
      await expect(next).toBeFocused();
    }
    await page.keyboard.press('Shift+Tab');
    await expect(cancel).toBeFocused();
  }
  await reason.focus();
  await page.keyboard.type('Typed, then left.');
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(opener).toBeFocused();

  await page.keyboard.press('Space');
  await expect(reason).toBeFocused();
  await expect(reason).toHaveValue('');
  // Enter in the box is a new line, not a suspension.
  await page.keyboard.type('Copied listings.');
  await page.keyboard.press('Enter');
  await page.keyboard.type('Twice.');
  await expect(reason).toHaveValue('Copied listings.\nTwice.');
  if (engine() !== 'webkit') await page.keyboard.press('Tab');
  else await confirm.focus();
  await expect(confirm).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(live(page)).toHaveText('Participant suspended.');
  await expect(page.locator('#main')).toBeFocused();
});

test.describe('JavaScript off', () => {
  test.use({ javaScriptEnabled: false });

  test('with JavaScript off the queue only reads: no button, the filter and the pages work', async ({ page }) => {
    // A browser without scripts cannot sign in through the pages: both steps go through the API.
    const html = await (await page.request.get(SIGN_IN)).text();
    const csrf = html.match(/<meta name="dw-csrf" content="([0-9A-F]{64})">/)![1];
    const headers = { 'X-CSRF-TOKEN': csrf, Origin: ORIGIN };
    expect((await page.request.post('/admin/api/auth/sign-in', {
      headers, data: { email: owner.email, password: owner.password, turnstileToken: PASS_TOKEN },
    })).status()).toBe(200);
    expect((await page.request.post('/admin/api/auth/sign-in/code', {
      headers, data: { code: authenticatorCode(owner.secret!) },
    })).status()).toBe(200);

    await page.goto(REPORTS);
    expect(await shown(page)).toEqual(OLDEST_FIRST);
    await expect(page.locator('.report-record').getByRole('button')).toHaveCount(0);
    await expect(page.getByRole('dialog')).toHaveCount(0);
    await page.getByRole('checkbox', { name: 'Dismissed', exact: true }).check();
    await page.getByRole('button', { name: 'Apply filters', exact: true }).click();
    await expect(page.locator('#list-range')).toHaveText('Showing 1–50 of 67');
    await page.getByRole('link', { name: 'Next', exact: true }).click();
    await expect(page.locator('#list-range')).toHaveText('Showing 51–67 of 67');
  });
});

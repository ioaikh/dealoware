import { test, expect, type Locator, type Page, type Request } from '@playwright/test';
import { expectNoSeriousAxeFindings } from './axe';
import { seedEntities, type PhotosSeeded, type ReportsSeeded } from './entities';
import { authenticatorCode, seedOwner, type Owner } from '../sign-in/owner';
import { answerCloudflare } from '../signed-out/cloudflare';

/**
 * The listings on hold (T23e; A2; task document 3.10 and T23-63) on S-B2 and S-B7, against the real
 * app and its API, signed in through the real pages, over the rows seed_entities.py writes (WORD
 * HOLD, REPORT ROWS and PHOTOS). Start it with e2e/console/run.sh.
 *
 * What the server writes into the pages, and every rule of the removal, is proven by the .NET tests
 * (AdminHeldListingsTests, AdminListingRemovalTests); these prove what the browser adds: Held
 * listings in the nav; a listing's findings with their words, as text; Remove listing beside
 * Release, its dialog with the server's numbers, its token in a header only, the sentence under the
 * reason box, a listing changed in another tab, the list again with "Listing removed.", the keyboard
 * alone, axe on each state, and 320 px. Release itself is field-checks.spec.ts's. And the listing's
 * photos: drawn with no image loaded, one that does not come, and Remove photo. The run's engine has
 * no photo store, so the tests answer for the pictures; the removal is the engine's own.
 */

const ORIGIN = 'https://admin.core.dealoware.com';
const SIGN_IN = '/admin/sign-in';
const CODE = '/admin/sign-in/code';
const HELD = '/admin/artifacts?onHold=true';
const API = '/admin/api/artifacts';
const PASS_TOKEN = process.env.CONSOLE_E2E_TURNSTILE_TOKEN ?? '';
const ARTIFACTS = process.env.CONSOLE_E2E_ARTIFACTS;

const NOTE = "The listing's owner will read this.";
const WHY = 'The listing offers what is not there.';
const REVIEW = 'Something about this listing changed, or this took more than five minutes. Nothing was removed. Check the numbers again, then remove it.';
const CONFLICT = 'This record changed after you opened it. Reload it and try again.';

/** The address of one picture; and the seeded photos' pictures, 48 by 24, red and green: the third does not come. */
const PICTURE = /^\/admin\/api\/photos\/[0-9a-f-]{36}$/;
const PICTURES = [
  '/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAA0JCgsKCA0LCgsODg0PEyAVExISEyccHhcgLikxMC4pLSwzOko+MzZGNywtQFdBRkxOUlNSMj5aYVpQYEpRUk//2wBDAQ4ODhMREyYVFSZPNS01T09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT0//wAARCAAYADADASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAb/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFgEBAQEAAAAAAAAAAAAAAAAAAAUG/8QAFBEBAAAAAAAAAAAAAAAAAAAAAP/aAAwDAQACEQMRAD8AngE5swAAAAAAAAAH/9k=',
  '/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAA0JCgsKCA0LCgsODg0PEyAVExISEyccHhcgLikxMC4pLSwzOko+MzZGNywtQFdBRkxOUlNSMj5aYVpQYEpRUk//2wBDAQ4ODhMREyYVFSZPNS01T09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT0//wAARCAAYADADASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAX/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFQEBAQAAAAAAAAAAAAAAAAAAAAX/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIRAxEAPwCQAkIQAAAAAAAAAD//2Q==',
];

let owner: Owner;
let seeded: ReportsSeeded & PhotosSeeded;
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

const live = (page: Page) => page.locator('#console-status');
const bicycle = () => seeded.artifacts['Red bicycle'];
const opener = (page: Page): Locator => page.locator('#record-actions').getByRole('button', { name: 'Remove listing', exact: true });
const dialogOf = (page: Page): Locator => page.locator('#report-remove-dialog');
const confirmOf = (page: Page): Locator => dialogOf(page).getByRole('button', { name: 'Remove listing', exact: true });

/** Every POST to the artifacts' API the page sends, from here on. */
function postsOf(page: Page): Request[] {
  const sent: Request[] = [];
  page.on('request', (r) => {
    if (r.method() === 'POST' && new URL(r.url()).pathname.startsWith(API)) sent.push(r);
  });
  return sent;
}

/** The console's API with the page's own tokens, as another tab of the operator would use it. */
async function patch(page: Page, path: string, data: object): Promise<void> {
  const read = await page.request.get(path);
  expect(read.status(), path).toBe(200);
  const csrf = await page.locator('meta[name="dw-csrf"]').getAttribute('content');
  const reply = await page.request.patch(path, {
    headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf ?? '', Origin: ORIGIN, 'If-Match': read.headers()['etag'] },
    data,
  });
  expect(reply.status(), `PATCH ${path}: ${await reply.text()}`).toBe(200);
}

test.beforeEach(async ({ page }) => {
  seeded = seedEntities({ reports: true, words: true, photos: true }) as ReportsSeeded & PhotosSeeded;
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
  await page.route((url) => PICTURE.test(url.pathname), async (route) => {
    const picture = PICTURES[seeded.photos.indexOf(new URL(route.request().url()).pathname.split('/').pop()!)];
    await route.fulfill(picture
      ? { status: 200, contentType: 'image/jpeg', body: Buffer.from(picture, 'base64') }
      : { status: 503, contentType: 'application/json', body: '{"error":"Try again shortly."}' });
  });
});

test.afterEach(() => {
  expect(cspMessages).toEqual([]);
  expect(pageErrors).toEqual([]);
});

// The suites after this one start from the rows without the reports and the hold.
test.afterAll(() => {
  seedEntities();
});

test('Held listings from the nav after Reports: the open holds; a listing\'s findings with their words, as text; Remove listing beside Release; axe; 320 px', async ({ page }) => {
  await signIn(page);
  const nav = page.getByRole('navigation', { name: 'Admin' });
  const labels = await nav.getByRole('link').allTextContents();
  expect(labels.indexOf('Held listings')).toBe(labels.indexOf('Reports') + 1);
  await nav.getByRole('link', { name: 'Held listings', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + HELD);
  await expectStyled(page);
  await expect(nav.locator('[aria-current="page"]')).toHaveText('Held listings');
  await expect(page.getByLabel('Has an open hold', { exact: true })).toBeChecked();
  await expect(page.locator('#list-table tbody tr')).toHaveCount(1);
  await expectNoSeriousAxeFindings(page, 'held_listings');

  // Without the filter it is Artifacts again.
  await page.getByLabel('Has an open hold', { exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + '/admin/artifacts');
  await expect(nav.locator('[aria-current="page"]')).toHaveText('Artifacts');
  await open(page, HELD);

  await page.getByRole('link', { name: 'Red bicycle', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/admin/artifacts/${bicycle()}`));
  await expectStyled(page);
  await expect(page.locator('#hold-why li')).toHaveText([
    'Prohibited list, Name: “made up word”',
    'Prohibited list, Description and facts: “<b>second</b> word”',
    'Field check, Location: the text is on no list',
  ]);
  await expect(page.locator('#hold-why mark')).toHaveText(['made up word', '<b>second</b> word']);
  await expect(page.locator('#hold-left-out')).toHaveText('3 more listed words');
  await expect(page.getByRole('button', { name: 'Release listing', exact: true })).toBeVisible();
  await expect(opener(page)).toBeVisible();
  await expectNoSeriousAxeFindings(page, 'listing_on_hold_for_words');
  await shot(page, 'listing_on_hold_for_words');

  await page.setViewportSize({ width: 320, height: 640 });
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
  await shot(page, 'listing_on_hold_for_words_320');
});

test('Remove listing: the numbers, "The listing\'s owner will read this.", a reason; one removal with its token in a header; back on Held listings with "Listing removed."; its reports settled; axe', async ({ page }) => {
  test.setTimeout(60_000);
  await signIn(page);
  await open(page, HELD);
  await page.getByRole('link', { name: 'Red bicycle', exact: true }).click();
  await expectStyled(page);
  const posts = postsOf(page);
  const dialog = dialogOf(page);

  const asked = page.waitForResponse((r) => r.url().endsWith('/removal-intent'));
  await opener(page).click();
  const intent = await (await asked).json() as { negotiationsEnded: number; offersCancelled: number; dealsKept: number; confirmToken: string };
  await expect(dialog).toBeVisible();
  await expect(dialog).toHaveAccessibleName('Remove this listing?');
  await expect(page.locator('#report-remove-about')).toHaveText('Listing: Red bicycle');
  expect(intent.negotiationsEnded).toBe(2);
  await expect(page.locator('#report-remove-numbers li')).toHaveText([
    `Negotiations that end: ${intent.negotiationsEnded}`,
    `Open offers that are cancelled: ${intent.offersCancelled}`,
    `Deals that stay as they are: ${intent.dealsKept}`,
  ]);
  const reason = dialog.getByLabel('Reason for the removal (required)', { exact: true });
  await expect(reason).toBeFocused();
  await expect(reason).toHaveAccessibleDescription(NOTE);
  await expectNoSeriousAxeFindings(page, 'listing_remove_dialog');
  await shot(page, 'listing_remove_dialog');

  await confirmOf(page).click();
  await expect(page.locator('#report-remove-error')).toHaveText('Write a reason.');
  await expect(reason).toBeFocused();
  await expectNoSeriousAxeFindings(page, 'listing_remove_error');
  await reason.fill(WHY);
  await confirmOf(page).click();

  await expect(live(page)).toHaveText('Listing removed.');
  await expect(page).toHaveURL(ORIGIN + HELD);
  await expect(page.locator('#main')).toBeFocused();
  await expect(page.locator('#list-miss')).toHaveText('No results match these filters.');
  expect(posts.map((r) => new URL(r.url()).pathname)).toEqual([
    `${API}/${bicycle()}/removal-intent`, `${API}/${bicycle()}/remove`, `${API}/${bicycle()}/remove`,
  ]);
  expect(posts[2].postDataJSON()).toEqual({ reason: WHY });
  expect((await posts[2].allHeaders())['x-admin-confirm-token']).toBe(intent.confirmToken);
  for (const request of posts) expect(request.url()).not.toContain(intent.confirmToken);

  // Said once: the page loaded again says nothing.
  await page.reload();
  await expectStyled(page);
  await expect(live(page)).toHaveText('');

  // Its reports are settled, and the removed listing's page offers nothing.
  await open(page, `/admin/reports?report=${seeded.reports.bicycle}`);
  await expect(page.locator('.report-record .badge').first()).toHaveText('Listing removed');
  await open(page, `/admin/artifacts/${bicycle()}?includeDeleted=true`);
  await expect(page.locator('main').getByRole('button')).toHaveCount(0);
});

test('A listing changed in another tab says so with Reload; a negotiation closed after the numbers were shown: they are shown again, the reason stays, and it goes through; axe', async ({ page }) => {
  test.setTimeout(60_000);
  await signIn(page);
  await open(page, `/admin/artifacts/${bicycle()}`);
  await patch(page, `${API}/${bicycle()}`, { name: 'Red bicycle, sold' });
  await opener(page).click();
  await expect(page.locator('#report-remove-alert')).toHaveText(CONFLICT);
  await expect(page.locator('#report-remove-numbers')).toBeHidden();
  await expect(dialogOf(page).getByRole('textbox')).toHaveCount(0);
  const reload = dialogOf(page).getByRole('button', { name: 'Reload', exact: true });
  await expect(reload).toBeFocused();
  await expectNoSeriousAxeFindings(page, 'listing_remove_conflict');
  await reload.click();
  await expect(page.locator('.details')).toContainText('Red bicycle, sold');
  await expectStyled(page);

  await opener(page).click();
  await expect(page.locator('#report-remove-negotiations')).toHaveText('2');
  await patch(page, `/admin/api/negotiations/${seeded.negotiations['second-bicycle']}`, { status: 'Closed' });
  const reason = dialogOf(page).getByRole('textbox');
  await reason.fill(WHY);
  await confirmOf(page).click();
  await expect(page.locator('#report-remove-alert')).toHaveText(REVIEW);
  await expect(page.locator('#report-remove-negotiations')).toHaveText('1');
  await expect(reason).toHaveValue(WHY);
  await expect(confirmOf(page)).toBeFocused();
  await confirmOf(page).click();
  await expect(live(page)).toHaveText('Listing removed.');
  // From the listing's own address the way back is the whole list.
  await expect(page).toHaveURL(ORIGIN + '/admin/artifacts');
});

test('keyboard only, and nothing else starts while the numbers are asked for: the other actions wait; Escape gives the focus back; Enter in the box is a new line; then the removal', async ({ page }) => {
  await signIn(page);
  await open(page, `/admin/artifacts/${bicycle()}`);
  let letGo!: () => void;
  const gate = new Promise<void>((resolve) => { letGo = resolve; });
  await page.route((url) => url.pathname.endsWith('/removal-intent'), async (route) => {
    await gate;
    await route.continue();
  });
  const others = ['Edit', 'Release listing', 'Delete'].map((name) => page.locator('#record-actions').getByRole('button', { name, exact: true }));
  await opener(page).focus();
  await expect.poll(() => opener(page).evaluate((el) => getComputedStyle(el).outlineStyle)).toBe('solid');
  await page.keyboard.press('Enter');
  for (const other of others) await expect(other).toBeDisabled();
  await expect(dialogOf(page)).toBeHidden();
  letGo();
  const reason = dialogOf(page).getByRole('textbox');
  await expect(reason).toBeFocused();
  for (const other of others) await expect(other).toBeEnabled();
  await page.keyboard.press('Escape');
  await expect(dialogOf(page)).toBeHidden();
  await expect(opener(page)).toBeFocused();

  await page.keyboard.press('Space');
  await expect(reason).toBeFocused();
  await expect(reason).toHaveValue('');
  await page.keyboard.type('Not there.');
  await page.keyboard.press('Enter');
  await page.keyboard.type('Twice.');
  await expect(reason).toHaveValue('Not there.\nTwice.');
  if (engine() !== 'webkit') await page.keyboard.press('Tab');
  else await confirmOf(page).focus();
  await expect(confirmOf(page)).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(live(page)).toHaveText('Listing removed.');
});

// ---- The listing's photos ----

const photoOf = (page: Page, number: number): Locator => page.locator('#photos .photo').nth(number - 1);
const photoButton = (page: Page, number: number): Locator => page.getByRole('button', { name: `Remove photo ${number}`, exact: true });
const photoDialog = (page: Page): Locator => page.locator('#report-photo-dialog');
const confirmPhoto = (page: Page): Locator => photoDialog(page).getByRole('button', { name: 'Remove photo', exact: true });

/** The colour in the middle of a drawn photo. */
async function colourOf(photo: Locator): Promise<'red' | 'green' | 'neither'> {
  const [r, g] = await photo.locator('canvas').evaluate((c: HTMLCanvasElement) =>
    Array.from(c.getContext('2d')!.getImageData(c.width / 2, c.height / 2, 1, 1).data));
  if (r > 150 && g < 80) return 'red';
  return g > 100 && r < 80 ? 'green' : 'neither';
}

test('A listing\'s photos on its page: drawn in their order, the first the cover, with no image loaded; one that does not come says so and can be removed all the same; axe; 320 px', async ({ page }) => {
  await signIn(page);
  await open(page, `/admin/artifacts/${bicycle()}`);
  const photos = page.getByRole('region', { name: 'Photos', exact: true });
  await expect(photos.locator('.photo[data-drawn]')).toHaveCount(2);
  await expect(photos.getByRole('img')).toHaveCount(2);
  await expect(photoOf(page, 1).getByRole('img', { name: 'Photo 1 of 3, the cover', exact: true })).toBeVisible();
  await expect(photoOf(page, 2).getByRole('img', { name: 'Photo 2 of 3', exact: true })).toBeVisible();
  expect(await colourOf(photoOf(page, 1))).toBe('red');
  expect(await colourOf(photoOf(page, 2))).toBe('green');
  await expect(photoOf(page, 3)).toContainText('This photo could not be loaded. Reload the page to try again.');
  await expect(photoOf(page, 3).locator('canvas')).toBeHidden();
  await expect(photos.locator('img')).toHaveCount(0);
  for (const number of [1, 2, 3]) await expect(photoButton(page, number)).toBeVisible();
  await expectNoSeriousAxeFindings(page, 'listing_photos');
  await shot(page, 'listing_photos');

  await page.setViewportSize({ width: 320, height: 640 });
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
  await shot(page, 'listing_photos_320');
});

test('Remove photo with the keyboard alone: one confirmation, Escape gives the focus back; one POST; "Photo removed."; the next one is the cover; the listing stays on hold; axe', async ({ page }) => {
  await signIn(page);
  await open(page, `/admin/artifacts/${bicycle()}`);
  const sent: Request[] = [];
  page.on('request', (r) => { if (r.method() === 'POST' && new URL(r.url()).pathname.startsWith('/admin/api/photos/')) sent.push(r); });

  await photoButton(page, 1).focus();
  await expect.poll(() => photoButton(page, 1).evaluate((el) => getComputedStyle(el).outlineStyle)).toBe('solid');
  await page.keyboard.press('Enter');
  await expect(photoDialog(page)).toBeVisible();
  await expect(photoDialog(page)).toHaveAccessibleName('Remove this photo?');
  await expect(page.locator('#report-photo-about')).toHaveText('Photo 1 of 3, the cover');
  await expect(photoDialog(page).getByRole('button', { name: 'Cancel', exact: true })).toBeFocused();
  await expectNoSeriousAxeFindings(page, 'photo_remove_dialog');
  await shot(page, 'photo_remove_dialog');
  await page.keyboard.press('Escape');
  await expect(photoDialog(page)).toBeHidden();
  await expect(photoButton(page, 1)).toBeFocused();
  expect(sent).toHaveLength(0);

  await page.keyboard.press('Space');
  await expect(photoDialog(page)).toBeVisible();
  await confirmPhoto(page).focus();
  await page.keyboard.press('Enter');
  await expect(live(page)).toHaveText('Photo removed.');
  await expect(page).toHaveURL(new RegExp(`/admin/artifacts/${bicycle()}$`));
  await expect(page.locator('#main')).toBeFocused();
  expect(sent.map((r) => new URL(r.url()).pathname)).toEqual([`/admin/api/photos/${seeded.photos[0]}/remove`]);
  expect((await sent[0].allHeaders())['if-match']).toBeUndefined();

  await expect(page.locator('#photos .photo-name')).toHaveText(['Photo 1 of 2, the cover', 'Photo 2 of 2']);
  await expect(photoOf(page, 1)).toHaveAttribute('data-drawn', '');
  expect(await colourOf(photoOf(page, 1))).toBe('green');
  await expect(page.locator('#hold-why')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Release listing', exact: true })).toBeVisible();
});

test('In edit mode there is no Remove photo, whose reload would lose what is typed; the photos stay in sight, and Cancel brings the buttons back', async ({ page }) => {
  await signIn(page);
  await open(page, `/admin/artifacts/${bicycle()}`);
  const removals = page.locator('#photos').getByRole('button');
  await expect(removals).toHaveCount(3);
  await page.getByRole('button', { name: 'Edit', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Cancel', exact: true })).toBeVisible();
  await expect(removals).toHaveCount(0);
  await expect(photoOf(page, 1).locator('canvas')).toBeVisible();
  await page.getByRole('button', { name: 'Cancel', exact: true }).click();
  await expect(removals).toHaveCount(3);
  await photoButton(page, 1).click();
  await expect(photoDialog(page)).toBeVisible();
});

test('Remove photo with no clear answer: a sentence and Reload, and the page shows what is there; axe', async ({ page }) => {
  await signIn(page);
  await open(page, `/admin/artifacts/${bicycle()}`);
  await page.route((url) => url.pathname.endsWith('/remove'), (route) => route.fulfill({ status: 500, contentType: 'application/json', body: '{}' }));
  await photoButton(page, 2).click();
  await confirmPhoto(page).click();
  await expect(page.locator('#report-photo-alert')).toHaveText("We couldn't confirm this. Reload the page to see whether it went through.");
  await expect(confirmPhoto(page)).toBeHidden();
  const reload = photoDialog(page).getByRole('button', { name: 'Reload', exact: true });
  await expect(reload).toBeFocused();
  await expectNoSeriousAxeFindings(page, 'photo_remove_error');
  await reload.click();
  await expectStyled(page);
  await expect(photoDialog(page)).toBeHidden();
  await expect(page.locator('#photos .photo-name')).toHaveCount(3);
});

import { test, expect, type Page, type Request } from '@playwright/test';
import { expectNoSeriousAxeFindings } from './axe';
import { seedEntities, type Seeded } from './entities';
import { authenticatorCode, seedOwner, type Owner } from '../sign-in/owner';
import { answerCloudflare } from '../signed-out/cloudflare';

/**
 * Edit mode of the detail pages (T05, A7 Step 9) against the real app and
 * its edit API, signed in through the real pages, over the entities
 * seed_entities.py writes (with its EDIT ROWS). Start it with
 * e2e/console/run.sh.
 *
 * What the server writes into each page (which controls, for which record)
 * is proven by the .NET tests (AdminEditPageTests); these prove what the
 * browser adds: edit mode and its one PATCH, the server's sentences inline,
 * the 409 and Reload, the confirm dialogs (keyboard, Escape, backdrop, one
 * request, Retry), the unsaved-changes guard, the session and token paths,
 * axe on view, edit, error and dialog states, and 320 px. Case ids:
 * TD-ADM-UI-na-B10 (narrowed: on an offer the console can only cancel),
 * na-expire, na-B11, na-B12, -axe and -kbd; and T24-35: a suspension and a
 * reinstatement, each asked about in the confirm dialog before its one PATCH.
 */

const ORIGIN = 'https://admin.core.dealoware.com';
const SIGN_IN = '/admin/sign-in';
const CODE = '/admin/sign-in/code';
const PASS_TOKEN = process.env.CONSOLE_E2E_TURNSTILE_TOKEN ?? '';
const ARTIFACTS = process.env.CONSOLE_E2E_ARTIFACTS;

const CONFLICT = 'This record changed after you opened it. Reload it and try again.';
const RETRY = "That didn't go through. Wait a moment and try again.";
const SESSION_ENDED = 'Your session has ended. Sign in again to continue.';
const SIGNED_OUT = "You've been signed out.";

/** The sign-in page with one of its notes: it takes the note off the address and says its sentence. */
async function expectSignInWith(page: Page, sentence: string): Promise<void> {
  await expect(page).toHaveURL(ORIGIN + SIGN_IN);
  await expect(page.locator('#form-status')).toHaveText(sentence);
  await expect(page.locator('.console-nav')).toHaveCount(0);
}

type EditSeeded = Seeded & {
  negotiations: Seeded['negotiations'] & Record<'expire-three' | 'expire-none' | 'window' | 'lapsed', string>;
  offers: Seeded['offers'] & Record<'expire-open-1' | 'expire-open-2' | 'expire-open-3' | 'expire-accepted', string>;
};

let owner: Owner;
let seeded: EditSeeded;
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

function here(page: Page): string {
  const url = new URL(page.url());
  return url.pathname + url.search + url.hash;
}

/** Every PATCH the page sends, from here on. */
function patchesOf(page: Page): Request[] {
  const sent: Request[] = [];
  page.on('request', (r) => {
    if (r.method() === 'PATCH') sent.push(r);
  });
  return sent;
}

/** Holds every PATCH until released, so the page can be read while its request is out. */
async function holdPatches(page: Page): Promise<() => void> {
  let release!: () => void;
  const gate = new Promise<void>((resolve) => { release = resolve; });
  await page.route((url) => url.pathname.startsWith('/admin/api/'), async (route) => {
    if (route.request().method() !== 'PATCH') return route.fallback();
    await gate;
    await route.continue();
  });
  return release;
}

/** Answers every PATCH with the given reply, without reaching the server. */
async function answerPatches(page: Page, status: number, body: object): Promise<void> {
  await page.route((url) => url.pathname.startsWith('/admin/api/'), async (route) => {
    if (route.request().method() !== 'PATCH') return route.fallback();
    await route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) });
  });
}

/** The focus is on an element inside the given one. */
async function focusInside(page: Page, selector: string): Promise<boolean> {
  return page.evaluate((s) => {
    const box = document.querySelector(s);
    return !!box && !!document.activeElement && box.contains(document.activeElement);
  }, selector);
}

const live = (page: Page) => page.locator('#console-status');
const editButton = (page: Page) => page.getByRole('button', { name: 'Edit', exact: true });
const saveButton = (page: Page) => page.getByRole('button', { name: 'Save', exact: true });

test.beforeEach(async ({ page }) => {
  seeded = seedEntities({ edit: true }) as EditSeeded;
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

// The suites after this one start from the rows without the edit ones.
test.afterAll(() => {
  seedEntities();
});

test('participant: Edit shows Display name and Active or Suspended; Save waits for a change; "Saving…" and one PATCH; "Changes saved."; axe; a screenshot', async ({ page }) => {
  await signIn(page);
  const casey = seeded.participants['Casey Novak'];
  // An address that names a result announces nothing: only the page itself, after a change it made, does.
  await open(page, `/admin/participants/${casey.id}#edit-saved`);
  await page.waitForTimeout(400);
  await expect(live(page)).toHaveText('');
  await open(page, `/admin/participants/${casey.id}`);
  await expect(editButton(page)).toBeVisible();
  await expect(page.locator('#edit-displayName')).toBeHidden();
  await expect(saveButton(page)).toBeHidden();
  await expectNoSeriousAxeFindings(page, 'edit_participant_view');

  await editButton(page).click();
  await expect(page.getByLabel('Display name', { exact: true })).toBeFocused();
  await expect(page.getByLabel('Display name', { exact: true })).toHaveValue('Casey Novak');
  await expect(page.getByRole('radio', { name: 'Suspended', exact: true })).toBeChecked();
  await expect(editButton(page)).toBeHidden();
  await expect(saveButton(page)).toBeDisabled();
  // What cannot change stays text.
  await expect(page.locator('.details')).toContainText('casey.novak@example.test');
  // Display name, the listing limit (T10) and the two radios.
  await expect(page.locator('main input:visible, main textarea:visible, main select:visible')).toHaveCount(4);
  expect(here(page)).toBe(`/admin/participants/${casey.id}`);
  await expectNoSeriousAxeFindings(page, 'edit_participant_edit');
  await shot(page, 'edit_participant_desktop');

  await page.getByLabel('Display name', { exact: true }).fill('Casey N. Novak');
  // The reason of the change (T24) is asked for only while the choice differs from the page's.
  const reason = page.getByLabel('Reason for the reinstatement (required)', { exact: true });
  await expect(reason).toBeHidden();
  await page.getByRole('radio', { name: 'Active', exact: true }).check();
  await expect(reason).toBeVisible();
  await expect(page.locator('#edit-reason-hint')).toHaveText('Kept in the audit log for good. Do not write names, emails or phone numbers.');
  await page.getByRole('radio', { name: 'Suspended', exact: true }).check();
  await expect(reason).toBeHidden();
  await page.getByRole('radio', { name: 'Active', exact: true }).check();
  await reason.fill('Looked into, in order.');
  await expectNoSeriousAxeFindings(page, 'edit_participant_reason');
  await expect(saveButton(page)).toBeEnabled();
  // Back to the page's own choice: the reason is not part of the save, and the save asks nothing.
  await page.getByRole('radio', { name: 'Suspended', exact: true }).check();

  const patches = patchesOf(page);
  const release = await holdPatches(page);
  await saveButton(page).dblclick();
  const saving = page.locator('#edit-save');
  await expect(saving).toHaveText('Saving…');
  await expect(saving).toBeDisabled();
  // While the save is out, nothing leaves the page and nothing asks.
  await page.getByRole('navigation', { name: 'Admin' }).getByRole('link', { name: 'Offers', exact: true }).click();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  expect(here(page)).toBe(`/admin/participants/${casey.id}`);
  release();

  await expect(live(page)).toHaveText('Changes saved.');
  expect(patches).toHaveLength(1);
  expect(patches[0].postDataJSON()).toEqual({ displayName: 'Casey N. Novak' });
  expect(patches[0].headers()['if-match']).toMatch(/^"\d+-[0-9a-f]{16}"$/);
  expect(patches[0].url()).toBe(`${ORIGIN}/admin/api/participants/${casey.id}`);
  await expect(page.locator('.details')).toContainText('Casey N. Novak');
  await expect(page.locator('.details .badge')).toHaveText(['Suspended']);
  await expect(editButton(page)).toBeFocused();
  expect(here(page)).toBe(`/admin/participants/${casey.id}`);
});

/** The value beside a term of the record, or no element. */
const detail = (page: Page, term: string) =>
  page.locator('.details .detail', { has: page.locator('dt', { hasText: new RegExp(`^${term}$`) }) }).locator('dd');

test('T24-35 suspend: an empty reason is refused under its box; the dialog says what will happen, Cancel has the focus, Escape keeps what was typed; "Suspending…" and one PATCH; the page shows the reason and the time; then a reinstatement the same way; axe; a screenshot', async ({ page }) => {
  test.setTimeout(60_000);
  await signIn(page);
  const alex = seeded.participants['Alex Rivera'];
  const address = `/admin/participants/${alex.id}`;
  await open(page, address);
  await expect(detail(page, 'Suspension reason')).toHaveCount(0);
  const patches = patchesOf(page);
  const dialog = page.getByRole('dialog');

  await editButton(page).click();
  await page.getByRole('radio', { name: 'Suspended', exact: true }).check();
  const reason = page.getByLabel('Reason for the suspension (required)', { exact: true });
  await expect(page.locator('#edit-reason-hint')).toHaveText(
    'The person will read this. Do not say who reported it, and do not write names, emails or phone numbers.');
  await expect(reason).toHaveAccessibleDescription(/The person will read this/);

  // Nothing typed, or only spaces: said under the box, with no dialog and nothing sent.
  await reason.fill('   ');
  await saveButton(page).click();
  await expect(page.locator('#edit-reason-error')).toHaveText('Write a reason.');
  await expect(reason).toHaveAttribute('aria-invalid', 'true');
  await expect(dialog).toHaveCount(0);
  expect(patches).toHaveLength(0);

  const why = 'Three listings copied from another site.\nThe pictures are not of the items.';
  await reason.fill(why);
  await saveButton(page).click();
  await expect(dialog).toBeVisible();
  await expect(dialog).toHaveAttribute('aria-modal', 'true');
  await expect(dialog).toHaveAccessibleName('Suspend participant Alex Rivera?');
  await expect(dialog.locator('#action-dialog-body')).toHaveText(
    'They are signed out everywhere within a minute. Their listings leave search. Their negotiations stay open. Every open report about them is settled.');
  await expect(dialog.getByRole('button', { name: 'Cancel', exact: true })).toBeFocused();
  await expect(page.locator('#edit-reason-error')).toHaveText('');
  await expectStyled(page);
  await expectNoSeriousAxeFindings(page, 'edit_suspend_dialog');
  await shot(page, 'edit_suspend_dialog_desktop');

  // Escape, and the backdrop: back to the form as it was, nothing sent.
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(saveButton(page)).toBeFocused();
  await expect(reason).toHaveValue(why);
  await saveButton(page).click();
  await expect(dialog).toBeVisible();
  await page.mouse.click(4, 4);
  await expect(dialog).toBeHidden();
  // The browser's Back is about the page: the dialog goes, and the page asks about what was typed.
  await saveButton(page).click();
  await expect(dialog).toBeVisible();
  await page.evaluate(() => history.back());
  const discard = page.getByRole('dialog', { name: 'Discard your changes?' });
  await expect(discard).toBeVisible();
  await expect(page.locator('#action-dialog')).toBeHidden();
  await discard.getByRole('button', { name: 'Keep editing', exact: true }).click();
  await expect(reason).toHaveValue(why);
  expect(patches).toHaveLength(0);

  // One request, however often it is pressed; the dialog does not close while it is out.
  await saveButton(page).click();
  const release = await holdPatches(page);
  await dialog.getByRole('button', { name: 'Suspend participant', exact: true }).dblclick();
  await expect(page.locator('#action-dialog-confirm')).toHaveText('Suspending…');
  await expect(page.locator('#action-dialog-confirm')).toBeDisabled();
  await page.keyboard.press('Escape');
  await page.keyboard.press('Escape');
  await expect(dialog).toBeVisible();
  release();
  await expect(live(page)).toHaveText('Changes saved.');
  expect(patches).toHaveLength(1);
  expect(patches[0].postDataJSON()).toEqual({ isActive: false, reason: why });
  expect(patches[0].headers()['if-match']).toMatch(/^"\d+-[0-9a-f]{16}"$/);
  expect(here(page)).toBe(address);

  // The record: why, with its line break, and since when.
  await expect(page.locator('.details .badge')).toHaveText(['Suspended']);
  await expect(detail(page, 'Suspension reason')).toHaveText(why, { useInnerText: true });
  await expect(detail(page, 'Suspended at')).toHaveText(/ ET$/);
  await expectNoSeriousAxeFindings(page, 'edit_participant_suspended');
  await shot(page, 'edit_participant_suspended');
  await page.unrouteAll({ behavior: 'wait' });

  // And back: the reinstatement's own words.
  await editButton(page).click();
  await page.getByRole('radio', { name: 'Active', exact: true }).check();
  await page.getByLabel('Reason for the reinstatement (required)', { exact: true }).fill('Looked into, in order.');
  await saveButton(page).click();
  await expect(dialog).toHaveAccessibleName('Reinstate participant Alex Rivera?');
  await expect(dialog.locator('#action-dialog-body')).toHaveText(
    'They can sign in again at once. Their listings are in search again. Their negotiations stay as they are.');
  await dialog.getByRole('button', { name: 'Reinstate participant', exact: true }).click();
  await expect(page.locator('.details .badge')).toHaveText(['Active']);
  await expect(live(page)).toHaveText('Changes saved.');
  expect(patches).toHaveLength(2);
  expect(patches[1].postDataJSON()).toEqual({ isActive: true, reason: 'Looked into, in order.' });
  await expect(detail(page, 'Suspension reason')).toHaveCount(0);
  await expect(detail(page, 'Suspended at')).toHaveCount(0);
});

test('T24-35 suspend refused: a field\'s sentence closes the dialog and stands under the field; a refusal without one stays in the dialog with Retry; Retry goes through', async ({ page }) => {
  await signIn(page);
  const eli = seeded.participants['Eli Moreau'];
  await open(page, `/admin/participants/${eli.id}`);
  const dialog = page.getByRole('dialog');
  const reason = page.getByLabel('Reason for the suspension (required)', { exact: true });
  await editButton(page).click();
  await page.getByRole('radio', { name: 'Suspended', exact: true }).check();
  await reason.fill('Copied listings.');

  await answerPatches(page, 400, { error: 'BadRequest', fields: { reason: 'Enter a reason of at most 500 characters.' } });
  await saveButton(page).click();
  await dialog.getByRole('button', { name: 'Suspend participant', exact: true }).click();
  await expect(dialog).toBeHidden();
  await expect(page.locator('#edit-reason-error')).toHaveText('Enter a reason of at most 500 characters.');
  await expect(reason).toHaveAttribute('aria-invalid', 'true');
  await expect(reason).toHaveValue('Copied listings.');
  await page.unrouteAll({ behavior: 'wait' });

  await answerPatches(page, 400, { error: 'BadRequest' });
  await saveButton(page).click();
  await dialog.getByRole('button', { name: 'Suspend participant', exact: true }).click();
  await expect(page.locator('#action-dialog-alert')).toContainText('Nothing was changed.');
  const retry = dialog.getByRole('button', { name: 'Retry', exact: true });
  await expect(retry).toBeFocused();
  await expectNoSeriousAxeFindings(page, 'edit_suspend_refused');
  await page.unrouteAll({ behavior: 'wait' });

  await retry.click();
  await expect(live(page)).toHaveText('Changes saved.');
  await expect(page.locator('.details .badge')).toHaveText(['Suspended']);
});

test('artifact: pick the subject entity when there are several; its description and the owner by typeahead; the page shows the new values', async ({ page }) => {
  await signIn(page);
  const parts = seeded.artifacts['Bike parts'];
  await open(page, `/admin/artifacts/${parts}`);
  await editButton(page).click();
  const ownerBox = page.getByRole('combobox', { name: 'Owner participant' });
  await expect(ownerBox).toBeFocused();
  await expect(ownerBox).toHaveValue('Dana Okafor');

  const entity = page.getByLabel('Subject entity', { exact: true });
  expect((await entity.locator('option').allTextContents()).sort()).toEqual(['Frame', 'Wheel']);
  await entity.selectOption({ label: 'Wheel' });
  await expect(page.getByLabel('Name (required)', { exact: true })).toHaveValue('Wheel');
  await expect(page.getByLabel('Description', { exact: true })).toHaveValue('Front wheel, 28 inch.');
  // Picking the entity is not a change.
  await expect(saveButton(page)).toBeDisabled();
  await page.getByLabel('Description', { exact: true }).fill('Front wheel, 28 inch.\nWith its tyre.');

  // Another entity over typed words: it asks; Keep editing keeps the entity and the words.
  await entity.selectOption({ label: 'Frame' });
  const discard = page.getByRole('dialog', { name: 'Discard your changes?' });
  await expect(discard).toBeVisible();
  await discard.getByRole('button', { name: 'Keep editing', exact: true }).click();
  await expect(discard).toBeHidden();
  await expect(entity.locator('option:checked')).toHaveText('Wheel');
  await expect(page.getByLabel('Name (required)', { exact: true })).toHaveValue('Wheel');
  await expect(page.getByLabel('Description', { exact: true })).toHaveValue('Front wheel, 28 inch.\nWith its tyre.');

  await ownerBox.fill('Blair');
  await page.getByRole('option', { name: 'Blair Chen', exact: true }).click();
  await expect(ownerBox).toHaveValue('Blair Chen');
  await expectNoSeriousAxeFindings(page, 'edit_artifact_edit');

  const patches = patchesOf(page);
  await saveButton(page).click();
  await expect(live(page)).toHaveText('Changes saved.');
  const body = patches[0].postDataJSON();
  expect(Object.keys(body).sort()).toEqual(['description', 'entityId', 'ownerParticipantId']);
  expect(body.description).toBe('Front wheel, 28 inch.\nWith its tyre.');
  expect(body.ownerParticipantId).toBe(seeded.participants['Blair Chen'].sub);
  await expect(page.locator('.details')).toContainText('With its tyre.');
  await expect(page.locator('.details')).toContainText('Blair Chen');
  await expect(page.locator('.details')).toContainText('Steel frame, 54 cm.');
});

test('a value the server refuses: its sentences under each field and in a summary that takes the focus and links to them; values kept; a refused change says so; axe', async ({ page }) => {
  await signIn(page);
  const bicycle = seeded.artifacts['Red bicycle'];
  await open(page, `/admin/artifacts/${bicycle}`);
  await editButton(page).click();
  const name = page.getByLabel('Name (required)', { exact: true });
  const ownerBox = page.getByRole('combobox', { name: 'Owner participant' });
  await name.fill('   ');
  await ownerBox.fill('nobody by this name');
  await expect(page.getByRole('option', { name: 'No matches', exact: true })).toBeVisible();
  const patches = patchesOf(page);
  await saveButton(page).click();

  const summary = page.locator('#edit-summary');
  await expect(summary).toBeFocused();
  await expect(summary.getByRole('heading')).toHaveText('Your changes were not saved.');
  await expect(summary.getByRole('link')).toHaveText(['Name is required.', 'Choose an existing participant.']);
  await expect(page.locator('#edit-name-error')).toHaveText('Name is required.');
  await expect(page.locator('#edit-ownerParticipantId-error')).toHaveText('Choose an existing participant.');
  await expect(name).toHaveAttribute('aria-invalid', 'true');
  await expect(ownerBox).toHaveAttribute('aria-invalid', 'true');
  await expect(name).toHaveValue('   ');
  await expect(ownerBox).toHaveValue('nobody by this name');
  expect(patches).toHaveLength(1);
  // Nothing typed comes back in an error.
  await expect(page.locator('main')).not.toContainText('nobody by this name', { useInnerText: true });
  await expectStyled(page);
  await expectNoSeriousAxeFindings(page, 'edit_errors');
  await shot(page, 'edit_errors_desktop');

  await summary.getByRole('link', { name: 'Name is required.' }).click();
  await expect(name).toBeFocused();
  expect(here(page)).toBe(`/admin/artifacts/${bicycle}`);
  await name.fill('Red bicycle, serviced');
  await expect(page.locator('#edit-name-error')).toHaveText('');

  // The generic refusal: one sentence, nothing changed, the values still there.
  await answerPatches(page, 400, { error: 'BadRequest' });
  await saveButton(page).click();
  await expect(page.locator('#edit-alert')).toHaveText("You can't do that. Nothing was changed.");
  await expect(page.locator('#edit-alert')).toBeFocused();
  await expect(name).toHaveValue('Red bicycle, serviced');
});

test('409: the server\'s sentence and Reload, typed values kept until then; Reload shows the record as it now is; axe; a screenshot', async ({ page }) => {
  await signIn(page);
  const dana = seeded.participants['Dana Okafor'];
  await open(page, `/admin/participants/${dana.id}`);
  await editButton(page).click();
  await page.getByLabel('Display name', { exact: true }).fill('Dana from the first tab');

  // Another tab saves first.
  const other = await page.context().newPage();
  await open(other, `/admin/participants/${dana.id}`);
  await editButton(other).click();
  await other.getByLabel('Display name', { exact: true }).fill('Dana from the second tab');
  await saveButton(other).click();
  await expect(live(other)).toHaveText('Changes saved.');
  await other.close();

  await saveButton(page).click();
  const conflict = page.locator('#edit-conflict');
  await expect(conflict).toBeFocused();
  await expect(conflict).toContainText(CONFLICT);
  await expect(page.getByLabel('Display name', { exact: true })).toHaveValue('Dana from the first tab');
  await expectStyled(page);
  await expectNoSeriousAxeFindings(page, 'edit_conflict');
  await shot(page, 'edit_conflict_desktop');

  await conflict.getByRole('button', { name: 'Reload', exact: true }).click();
  await expect(page.locator('.details')).toContainText('Dana from the second tab');
  await expect(editButton(page)).toBeVisible();
  await expect(page.locator('#edit-conflict')).toBeHidden();
  await expect(page.locator('#edit-displayName')).toBeHidden();
  await editButton(page).click();
  await expect(page.getByLabel('Display name', { exact: true })).toHaveValue('Dana from the second tab');
  expect(here(page)).toBe(`/admin/participants/${dana.id}`);
});

test('409 then Reload: the page starts again from the record as stored, never from what was picked before (a radio, the subject entity)', async ({ page }) => {
  await signIn(page);
  const dana = seeded.participants['Dana Okafor'];
  await open(page, `/admin/participants/${dana.id}`);
  await editButton(page).click();
  await page.getByRole('radio', { name: 'Suspended', exact: true }).check();
  await page.getByLabel('Reason for the suspension (required)', { exact: true }).fill('Copied listings.');

  const other = await page.context().newPage();
  await open(other, `/admin/participants/${dana.id}`);
  await editButton(other).click();
  await other.getByLabel('Display name', { exact: true }).fill('Dana O.');
  await saveButton(other).click();
  await expect(live(other)).toHaveText('Changes saved.');

  // A suspension asks first (T24), so its conflict is said in the dialog, with Reload in place of the action.
  await saveButton(page).click();
  const dialog = page.getByRole('dialog', { name: 'Suspend participant Dana Okafor?' });
  await dialog.getByRole('button', { name: 'Suspend participant', exact: true }).click();
  await expect(page.locator('#action-dialog-alert')).toHaveText(CONFLICT);
  await expect(dialog.getByRole('button', { name: 'Suspend participant', exact: true })).toBeHidden();
  await dialog.getByRole('button', { name: 'Reload', exact: true }).click();
  await expect(page.locator('.details')).toContainText('Dana O.');
  await expect(page.locator('.details .badge')).toHaveText(['Active']);
  await editButton(page).click();
  await expect(page.getByRole('radio', { name: 'Active', exact: true })).toBeChecked();
  await expect(page.getByRole('radio', { name: 'Suspended', exact: true })).not.toBeChecked();
  await expect(saveButton(page)).toBeDisabled();

  // Several subject entities: after Reload the pick and the boxes agree, on the first one.
  const parts = seeded.artifacts['Bike parts'];
  await open(page, `/admin/artifacts/${parts}`);
  await editButton(page).click();
  const entity = page.getByLabel('Subject entity', { exact: true });
  const first = (await entity.locator('option:checked').textContent()) ?? '';
  const second = first === 'Frame' ? 'Wheel' : 'Frame';
  await entity.selectOption({ label: second });
  await page.getByLabel('Description', { exact: true }).fill('Typed in the first tab.');

  await open(other, `/admin/artifacts/${parts}`);
  await editButton(other).click();
  const otherOwner = other.getByRole('combobox', { name: 'Owner participant' });
  await otherOwner.fill('Eli');
  await other.getByRole('option', { name: 'Eli Moreau', exact: true }).click();
  await saveButton(other).click();
  await expect(live(other)).toHaveText('Changes saved.');
  await other.close();

  await saveButton(page).click();
  await expect(page.locator('#edit-conflict')).toContainText(CONFLICT);
  await page.getByRole('button', { name: 'Reload', exact: true }).click();
  await expect(page.locator('.details')).toContainText('Eli Moreau');
  await editButton(page).click();
  await expect(entity.locator('option:checked')).toHaveText(first);
  await expect(page.getByLabel('Name (required)', { exact: true })).toHaveValue(first);
  await expect(page.getByLabel('Description', { exact: true })).not.toHaveValue('Typed in the first tab.');
  await expect(page.getByRole('combobox', { name: 'Owner participant' })).toHaveValue('Eli Moreau');
  await expect(saveButton(page)).toBeDisabled();
});

test('Expire negotiation: the server\'s count, focus on Cancel, Escape and the backdrop change nothing, "Expiring…" and one request, its open offers cancelled; axe; a screenshot', async ({ page }) => {
  await signIn(page);
  const id = seeded.negotiations['expire-three'];
  await open(page, `/admin/negotiations/${id}`);
  const expire = page.getByRole('button', { name: 'Expire negotiation', exact: true });
  const patches = patchesOf(page);

  // By keyboard.
  await expire.focus();
  await page.keyboard.press('Enter');
  const dialog = page.getByRole('dialog');
  await expect(dialog).toBeVisible();
  await expect(dialog).toHaveAttribute('aria-modal', 'true');
  await expect(dialog).toHaveAccessibleName(`Expire negotiation ${id}?`);
  await expect(dialog.locator('#action-dialog-body')).toHaveText('3 open offers will be cancelled.');
  const cancel = dialog.getByRole('button', { name: 'Cancel', exact: true });
  const confirm = dialog.getByRole('button', { name: 'Expire negotiation', exact: true });
  await expect(cancel).toBeFocused();
  if (engine() !== 'webkit') {
    // The focus stays in the dialog.
    for (let i = 0; i < 4; i += 1) {
      await page.keyboard.press('Tab');
      expect(await focusInside(page, '#action-dialog')).toBe(true);
    }
  }
  await expectStyled(page);
  await expectNoSeriousAxeFindings(page, 'edit_expire_dialog');
  await shot(page, 'edit_expire_dialog_desktop');

  await confirm.focus();
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(expire).toBeFocused();
  // The backdrop.
  await expire.click();
  await expect(dialog).toBeVisible();
  await page.mouse.click(4, 4);
  await expect(dialog).toBeHidden();
  expect(patches).toHaveLength(0);
  await expect(page.locator('.details .badge')).toHaveText(['Open']);

  // A double click sends one request.
  await expire.click();
  const release = await holdPatches(page);
  await confirm.dblclick();
  const busy = page.locator('#action-dialog-confirm');
  await expect(busy).toHaveText('Expiring…');
  await expect(busy).toBeDisabled();
  release();
  await expect(live(page)).toHaveText(`Negotiation ${id} expired.`);
  expect(patches).toHaveLength(1);
  expect(patches[0].postDataJSON()).toEqual({ status: 'Expired' });
  await expect(page.locator('.details .badge')).toHaveText(['Expired']);
  // Final: no action left but Delete.
  await expect(page.locator('main').getByRole('button')).toHaveText(['Delete']);

  for (const offer of ['expire-open-1', 'expire-open-2', 'expire-open-3'] as const) {
    await open(page, `/admin/offers/${seeded.offers[offer]}`);
    await expect(page.locator('.details .badge')).toHaveText(['Cancelled']);
  }
  await open(page, `/admin/offers/${seeded.offers['expire-accepted']}`);
  await expect(page.locator('.details .badge')).toHaveText(['Accepted']);
});

test('Expire refused: the dialog stays with "Nothing was changed." and Retry; Retry goes through; with no open offers the dialog says so', async ({ page }) => {
  await signIn(page);
  const id = seeded.negotiations['expire-none'];
  await open(page, `/admin/negotiations/${id}`);
  await page.getByRole('button', { name: 'Expire negotiation', exact: true }).click();
  const dialog = page.getByRole('dialog');
  await expect(dialog.locator('#action-dialog-body')).toHaveText('No open offers will be cancelled.');

  await answerPatches(page, 400, { error: 'BadRequest' });
  await dialog.getByRole('button', { name: 'Expire negotiation', exact: true }).click();
  await expect(dialog.locator('#action-dialog-alert')).toHaveText('Nothing was changed.');
  const retry = dialog.getByRole('button', { name: 'Retry', exact: true });
  await expect(retry).toBeFocused();
  await expect(dialog).toBeVisible();
  await expectNoSeriousAxeFindings(page, 'edit_expire_failed');

  await page.unroute((url) => url.pathname.startsWith('/admin/api/'));
  await page.unrouteAll({ behavior: 'wait' });
  await retry.click();
  await expect(live(page)).toHaveText(`Negotiation ${id} expired.`);
  await expect(page.locator('.details .badge')).toHaveText(['Expired']);
});

test('negotiation: Ends at in ET, refused before Starts at with the server\'s sentence, saved after it; then Close; a lapsed one can only be expired', async ({ page }) => {
  await signIn(page);
  const id = seeded.negotiations.window;
  await open(page, `/admin/negotiations/${id}`);
  await editButton(page).click();
  const endsAt = page.getByLabel('Ends at', { exact: true });
  await expect(endsAt).toBeFocused();
  // 17:00 UTC on 15 January is noon in New York.
  await expect(endsAt).toHaveValue('2099-01-15T12:00');
  await expect(page.locator('#edit-endsAt-hint')).toHaveText('Eastern Time (ET).');

  await endsAt.fill('2098-12-31T09:00');
  await saveButton(page).click();
  await expect(page.locator('#edit-endsAt-error')).toHaveText('Ends at must be after Starts at.');
  await expect(page.locator('#edit-summary')).toBeFocused();

  const patches = patchesOf(page);
  await endsAt.fill('2099-02-01T09:30');
  await saveButton(page).click();
  await expect(live(page)).toHaveText('Changes saved.');
  expect(patches[0].postDataJSON()).toEqual({ endsAt: '2099-02-01T14:30:00.000Z' });
  await expect(page.locator('.details')).toContainText('Feb 1, 2099, 9:30 AM ET');

  await page.getByRole('button', { name: 'Close negotiation', exact: true }).click();
  const dialog = page.getByRole('dialog');
  await expect(dialog).toHaveAccessibleName(`Close negotiation ${id}?`);
  await expect(dialog.locator('#action-dialog-body')).toHaveText('No open offers will be cancelled.');
  await expect(dialog.getByRole('button', { name: 'Cancel', exact: true })).toBeFocused();
  await dialog.getByRole('button', { name: 'Close negotiation', exact: true }).click();
  await expect(live(page)).toHaveText(`Negotiation ${id} closed.`);
  await expect(page.locator('.details .badge')).toHaveText(['Closed']);

  await open(page, `/admin/negotiations/${seeded.negotiations.lapsed}`);
  await expect(page.locator('main').getByRole('button')).toHaveText(['Expire negotiation', 'Delete']);
});

test('offer: no field to change, only Cancel offer; Keep offer has the focus, Escape keeps it; cancelled, its amount and terms as sent', async ({ page }) => {
  await signIn(page);
  const id = seeded.offers.terms;
  await open(page, `/admin/offers/${id}`);
  await expect(editButton(page)).toHaveCount(0);
  await expect(page.locator('main input, main textarea, main select')).toHaveCount(0);
  const cancelOffer = page.getByRole('button', { name: 'Cancel offer', exact: true });
  await cancelOffer.click();
  const dialog = page.getByRole('dialog');
  await expect(dialog).toHaveAccessibleName(`Cancel offer ${id}?`);
  await expect(dialog.locator('#action-dialog-body')).toHaveText('Its amount, currency and terms stay as sent. Cancelled is final.');
  const keep = dialog.getByRole('button', { name: 'Keep offer', exact: true });
  await expect(keep).toBeFocused();
  await expectNoSeriousAxeFindings(page, 'edit_cancel_offer_dialog');
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(cancelOffer).toBeFocused();

  const patches = patchesOf(page);
  await cancelOffer.click();
  await dialog.getByRole('button', { name: 'Cancel offer', exact: true }).click();
  await expect(live(page)).toHaveText(`Offer ${id} cancelled.`);
  expect(patches.map((p) => p.postDataJSON())).toEqual([{ status: 'Cancelled' }]);
  await expect(page.locator('.details .badge')).toHaveText(['Cancelled']);
  await expect(page.locator('.details')).toContainText('1,250.50 USD');
  await expect(page.locator('.details')).toContainText('Cash or bank transfer.');
  await expect(page.locator('main').getByRole('button')).toHaveText(['Delete']);
});

test('T13: a Paused negotiation offers Close only, which cancels its frozen offer; an Agreed one offers nothing; a frozen offer no Cancel offer', async ({ page }) => {
  await signIn(page);
  await open(page, `/admin/offers/${seeded.offers.frozen}`);
  await expect(page.locator('main').getByRole('button')).toHaveText(['Delete']);
  await open(page, `/admin/negotiations/${seeded.negotiations.agreed}`);
  await expect(page.locator('main').getByRole('button')).toHaveText(['Delete']);

  const id = seeded.negotiations.paused;
  await open(page, `/admin/negotiations/${id}`);
  await expect(editButton(page)).toHaveCount(0);
  await expect(page.locator('main').getByRole('button')).toHaveText(['Close negotiation', 'Delete']);
  const patches = patchesOf(page);
  await page.getByRole('button', { name: 'Close negotiation', exact: true }).click();
  const dialog = page.getByRole('dialog');
  await expect(dialog).toHaveAccessibleName(`Close negotiation ${id}?`);
  await expect(dialog.locator('#action-dialog-body')).toHaveText('1 open offer will be cancelled.');
  await dialog.getByRole('button', { name: 'Close negotiation', exact: true }).click();
  await expect(live(page)).toHaveText(`Negotiation ${id} closed.`);
  await expect(page.locator('.details .badge')).toHaveText(['Closed']);
  expect(patches.map((p) => p.postDataJSON())).toEqual([{ status: 'Closed' }]);
  await open(page, `/admin/offers/${seeded.offers.frozen}`);
  await expect(page.locator('.details .badge')).toHaveText(['Cancelled']);
});

test('unsaved changes: nothing asked with nothing changed; a link, Back and Sign out ask "Discard your changes?"; Keep editing keeps them, Discard leaves; Cancel puts them back; axe', async ({ page }) => {
  await signIn(page);
  const alex = seeded.participants['Alex Rivera'];
  const address = `/admin/participants/${alex.id}`;
  await open(page, address);
  const name = page.getByLabel('Display name', { exact: true });

  // Nothing changed: Back leaves edit mode, and a link leaves the page, without a question.
  await editButton(page).click();
  await page.evaluate(() => history.back());
  await expect(name).toBeHidden();
  await expect(editButton(page)).toBeFocused();
  expect(here(page)).toBe(address);
  await editButton(page).click();
  await page.getByRole('navigation', { name: 'Admin' }).getByRole('link', { name: 'Offers', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + '/admin/offers');
  // Edit mode's history entry went first: one Back is the record, the next the page before it.
  await page.goBack();
  await expect(page).toHaveURL(ORIGIN + address);
  await expect(editButton(page)).toBeVisible();
  await page.goBack();
  await expect(page).toHaveURL(ORIGIN + '/admin/');

  await open(page, address);
  await editButton(page).click();
  await name.fill('Alex R.');
  const discard = page.getByRole('dialog', { name: 'Discard your changes?' });
  const keep = discard.getByRole('button', { name: 'Keep editing', exact: true });

  // A link.
  await page.getByRole('link', { name: 'Back to list', exact: true }).click();
  await expect(discard).toBeVisible();
  await expect(keep).toBeFocused();
  await expectStyled(page);
  await expectNoSeriousAxeFindings(page, 'edit_discard_dialog');
  await keep.click();
  await expect(discard).toBeHidden();
  await expect(name).toHaveValue('Alex R.');
  expect(here(page)).toBe(address);

  // Escape is Keep editing.
  await page.getByRole('link', { name: 'Back to list', exact: true }).click();
  await expect(discard).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(discard).toBeHidden();
  await expect(name).toHaveValue('Alex R.');

  // Back.
  await page.evaluate(() => history.back());
  await expect(discard).toBeVisible();
  await keep.click();
  await expect(name).toHaveValue('Alex R.');
  expect(here(page)).toBe(address);

  // Sign out.
  await page.getByRole('button', { name: 'Sign out', exact: true }).click();
  await expect(discard).toBeVisible();
  await keep.click();
  await expect(name).toHaveValue('Alex R.');
  expect(here(page)).toBe(address);

  // Cancel: the page's values back, no question.
  await page.getByRole('button', { name: 'Cancel', exact: true }).click();
  await expect(discard).toBeHidden();
  await expect(name).toBeHidden();
  await expect(page.locator('.details')).toContainText('Alex Rivera');
  await editButton(page).click();
  await expect(name).toHaveValue('Alex Rivera');

  // Discard leaves.
  await name.fill('Alex R.');
  await page.getByRole('navigation', { name: 'Admin' }).getByRole('link', { name: 'Stats', exact: true }).click();
  await expect(discard).toBeVisible();
  await discard.getByRole('button', { name: 'Discard', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + '/admin/');
  await open(page, address);
  await expect(page.locator('.details')).toContainText('Alex Rivera');

  // Sign out, then Discard: signed out.
  await editButton(page).click();
  await name.fill('Alex R.');
  await page.getByRole('button', { name: 'Sign out', exact: true }).click();
  await expect(discard).toBeVisible();
  await discard.getByRole('button', { name: 'Discard', exact: true }).click();
  await expectSignInWith(page, SIGNED_OUT);
});

test('history in edit mode: a reload starts in view mode, loads once and Back leaves; the skip link keeps edit mode; Forward then Edit then Back leaves edit mode', async ({ page }) => {
  await signIn(page);
  const alex = seeded.participants['Alex Rivera'];
  const address = `/admin/participants/${alex.id}`;
  await open(page, address);
  const name = page.getByLabel('Display name', { exact: true });
  // Documents loaded (a history step within the page is not one).
  let loads = 0;
  page.on('load', () => { loads += 1; });

  // The skip link while editing: edit mode and the typing stay, the focus is in main, no history entry.
  await editButton(page).click();
  await name.fill('Alex R.');
  const skip = page.getByRole('link', { name: 'Skip to main content', exact: true });
  await skip.focus();
  await page.keyboard.press('Enter');
  await expect(page.locator('#main')).toBeFocused();
  await expect(name).toBeVisible();
  await expect(name).toHaveValue('Alex R.');
  await expect(page.getByRole('dialog')).toHaveCount(0);
  expect(here(page)).toBe(address);
  // Back still asks once: the skip link added no entry.
  await name.focus();
  await page.evaluate(() => history.back());
  const discard = page.getByRole('dialog', { name: 'Discard your changes?' });
  await expect(discard).toBeVisible();
  // Keep editing gives the focus back to the field typed in.
  await discard.getByRole('button', { name: 'Keep editing', exact: true }).click();
  await expect(name).toBeFocused();
  await expect(name).toHaveValue('Alex R.');

  // A reload in edit mode: the page starts in view mode on a plain entry, loads once and adds no
  // history entry. Back then leaves within two steps (the record's own entry is still behind this
  // one) and stays left. The reload is the page's own (location.reload), as F5 is: Playwright's
  // page.reload() in Firefox loads the address as a new history entry, even on a page with no
  // script, so it would add a Back that no owner meets.
  // This is edit mode's own entry (Keep editing stepped forward onto it, which takes a moment), so
  // the reload below lands on it and the page's handling of that runs.
  await expect.poll(() => page.evaluate(() => history.state)).toEqual({ dwEdit: true });
  const entries = await page.evaluate(() => history.length);
  loads = 0;
  await Promise.all([
    page.waitForEvent('load'),
    page.evaluate(() => { setTimeout(() => location.reload(), 0); }),
  ]);
  await expectStyled(page);
  expect(await page.evaluate(() => history.length)).toBe(entries);
  await expect(editButton(page)).toBeVisible();
  await expect(name).toBeHidden();
  expect(await page.evaluate(() => history.state)).toBeNull();
  await page.waitForTimeout(500);
  expect(loads).toBe(1);
  expect(here(page)).toBe(address);
  // Each Back is the page's own history.back(). A step may land on the record's own entry without
  // loading a page (Chromium) or by loading one (Firefox), so a step counts as done once the
  // document is a new one, a popstate came, or the address changed; never by waiting for a load.
  const steps: string[] = [];
  let backs = 0;
  while (here(page) !== '/admin/' && backs < 3) {
    const from = here(page);
    await page.evaluate(() => {
      const w = window as unknown as { dwStep?: string };
      w.dwStep = 'waiting';
      window.addEventListener('popstate', () => { w.dwStep = 'popped'; }, { once: true });
      history.back();
    });
    await expect.poll(async () => {
      if (here(page) !== from) return true;
      try {
        return await page.evaluate(() => (window as unknown as { dwStep?: string }).dwStep !== 'waiting');
      } catch {
        return false;
      }
    }).toBe(true);
    await page.waitForLoadState('domcontentloaded');
    backs += 1;
    steps.push(`${backs}: ${here(page)} length ${await page.evaluate(() => history.length)}`);
  }
  expect(here(page), steps.join('; ')).toBe('/admin/');
  expect(backs, steps.join('; ')).toBeLessThanOrEqual(2);
  await page.waitForTimeout(500);
  await expect(page).toHaveURL(ORIGIN + '/admin/');

  // Edit, Back, Forward (view mode on the old entry), Edit, Back: edit mode closes.
  await open(page, address);
  await editButton(page).click();
  await page.evaluate(() => history.back());
  await expect(name).toBeHidden();
  await page.evaluate(() => history.forward());
  await expect.poll(() => page.evaluate(() => history.state)).toBeNull();
  await expect(name).toBeHidden();
  await editButton(page).click();
  await expect(name).toBeVisible();
  await page.evaluate(() => history.back());
  await expect(name).toBeHidden();
  await expect(editButton(page)).toBeFocused();
  expect(here(page)).toBe(address);
});

test('the session and the token: a 401 goes to sign-in with "session ended"; a refused token loads the page anew once, which says to try again; no answer says to try again', async ({ page }) => {
  await signIn(page);
  const eli = seeded.participants['Eli Moreau'];
  const address = `/admin/participants/${eli.id}`;

  // No answer at all.
  await open(page, address);
  await page.route((url) => url.pathname.startsWith('/admin/api/'), async (route) => {
    if (route.request().method() !== 'PATCH') return route.fallback();
    await route.abort('failed');
  });
  await editButton(page).click();
  await page.getByLabel('Display name', { exact: true }).fill('Eli M.');
  await saveButton(page).click();
  await expect(page.locator('#edit-alert')).toHaveText(RETRY);
  await expect(page.getByLabel('Display name', { exact: true })).toHaveValue('Eli M.');
  await page.unrouteAll({ behavior: 'wait' });

  // 403: the token was refused; still signed in, so the page loads anew once.
  await open(page, address);
  await answerPatches(page, 403, { error: 'Forbidden' });
  await editButton(page).click();
  await page.getByLabel('Display name', { exact: true }).fill('Eli M.');
  await saveButton(page).click();
  await expect(live(page)).toHaveText(RETRY);
  expect(here(page)).toBe(address);
  await expect(page.locator('#edit-displayName')).toBeHidden();
  await page.unrouteAll({ behavior: 'wait' });

  // 401 from the session gate.
  await open(page, address);
  await answerPatches(page, 401, { error: 'Unauthorized' });
  await editButton(page).click();
  await page.getByLabel('Display name', { exact: true }).fill('Eli M.');
  await saveButton(page).click();
  await expectSignInWith(page, SESSION_ENDED);
});

test('keyboard only: Edit, a field, Enter saves; at 320 px nothing scrolls sideways and every control is big enough; axe; a screenshot', async ({ page }) => {
  await signIn(page);
  const blair = seeded.participants['Blair Chen'];
  await open(page, `/admin/participants/${blair.id}`);
  await editButton(page).focus();
  await page.keyboard.press('Enter');
  const name = page.getByLabel('Display name', { exact: true });
  await expect(name).toBeFocused();
  await expect.poll(() => name.evaluate((el) => getComputedStyle(el).outlineStyle)).toBe('solid');
  await page.keyboard.press('ControlOrMeta+a');
  await page.keyboard.type('Blair C.');
  await page.keyboard.press('Enter');
  await expect(live(page)).toHaveText('Changes saved.');
  await expect(page.locator('.details')).toContainText('Blair C.');

  await page.setViewportSize({ width: 320, height: 900 });
  await open(page, `/admin/artifacts/${seeded.artifacts['Bike parts']}`);
  await editButton(page).click();
  const size = await page.evaluate(() => ({ content: document.documentElement.scrollWidth, viewport: document.documentElement.clientWidth }));
  expect(size.content).toBeLessThanOrEqual(size.viewport);
  for (const target of await page.locator('main button:visible, main input:visible, main select:visible, main textarea:visible').all()) {
    const box = await target.boundingBox();
    if (!box || box.width === 0) continue;
    expect(Math.round(box.height)).toBeGreaterThanOrEqual(24);
    expect(Math.round(box.width)).toBeGreaterThanOrEqual(24);
  }
  await expectNoSeriousAxeFindings(page, 'edit_artifact_320');
  await shot(page, 'edit_artifact_320');
});

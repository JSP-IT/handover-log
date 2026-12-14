// Captures the README screenshots from running instances with the sample data (see the README, "Sample data"), and
// checks the pages with axe-core (WCAG 2.1 A and AA, including colour contrast) in the light and the dark theme.
//   npm install --no-save playwright-core axe-core
//   node scripts/screenshots.mjs <English base URL> [Finnish base URL] [--modules <folder with node_modules>]...
// The sample data is written in the default language of the instance, so the English and Finnish screenshots come
// from separate instances (App__DefaultLanguage=en and fi). The English set goes to docs/screenshots/. With a Finnish
// base URL, the README's Finnish images are taken too, and the whole set again in Finnish into docs/screenshots/fi/
// (same file names). Start both instances at the same time: the sample data follows the time of day. Uses the
// locally installed Microsoft Edge (set
// BROWSER_CHANNEL=chrome for Google Chrome). --modules looks for playwright-core and axe-core in other folders too.
import { mkdir, readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const args = process.argv.slice(2);
const folders = [fileURLToPath(new URL('..', import.meta.url))];
const urls = [];
for (let i = 0; i < args.length; i++) {
  if (args[i] === '--modules') folders.push(args[++i]);
  else urls.push(args[i]);
}
function load(name) {
  for (const folder of folders) {
    try {
      return createRequire(join(folder, 'package.json')).resolve(name);
    } catch { /* try the next folder */ }
  }
  throw new Error(`${name} not found: npm install --no-save ${name}, or give --modules`);
}
const { chromium } = createRequire(import.meta.url)(load('playwright-core'));
const axeSource = await readFile(join(load('axe-core'), '..', 'axe.min.js'), 'utf8');

const [enBase = 'http://localhost:8080', fiBase] = urls;
const out = fileURLToPath(new URL('../docs/screenshots/', import.meta.url));
await mkdir(out, { recursive: true });

// Date inputs follow the browser's own language, so each language gets its own browser.
const browsers = {};
const browserFor = async (locale) => (browsers[locale] ??= await chromium.launch({ channel: process.env.BROWSER_CHANNEL ?? 'msedge', args: [`--lang=${locale}`] }));
const problems = [];
const desktop = { viewport: { width: 1440, height: 900 } };
const phone = { viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, isMobile: true, hasTouch: true };

async function session(base, email, { device = desktop, locale = 'en-GB', colorScheme = 'light' } = {}) {
  // The axe-core script is added to the pages, which the Content Security Policy would refuse.
  const context = await (await browserFor(locale)).newContext({ ...device, locale, colorScheme, bypassCSP: true });
  const page = await context.newPage();
  const tag = `[${base} ${email} ${colorScheme}]`;
  page.on('console', (m) => { if (m.type() === 'error' || m.type() === 'warning') problems.push(`${tag} console ${m.type()}: ${m.text()}`); });
  page.on('pageerror', (e) => problems.push(`${tag} page error: ${e.message}`));
  page.on('response', (r) => { if (r.status() >= 400) problems.push(`${tag} HTTP ${r.status()} ${r.url()}`); });
  await page.goto(`${base}/login`);
  await page.fill('#email', email);
  await page.fill('#password', 'demo-password');
  await Promise.all([page.waitForURL((u) => !u.pathname.startsWith('/login')), page.click('button.btn-block[type=submit]')]);
  return { context, page, base, tag };
}

// Interactive pages are ready when the Blazor circuit is connected; give it a moment after loading.
async function open({ page, base }, path, height) {
  await page.setViewportSize({ width: page.viewportSize().width, height: height ?? page.viewportSize().height });
  await page.goto(`${base}${path}`);
  await page.waitForLoadState('networkidle');
  await page.waitForTimeout(1200);
}

// The page of the first handover that the history lists for a query.
async function openFirst(s, query, height) {
  await open(s, `/history?${query}`);
  const href = await s.page.locator('.card-list a[href^="/handovers/"]').first().getAttribute('href');
  await open(s, href, height);
  return href;
}

const checked = [];
async function axe({ page, tag }, name) {
  if (!(await page.evaluate(() => typeof window.axe !== 'undefined'))) await page.evaluate(axeSource);
  const result = await page.evaluate(async () => {
    const r = await window.axe.run(document, { runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'] } });
    return r.violations.map((v) => `${v.id} (${v.impact}): ${v.nodes.length} element(s), e.g. ${v.nodes[0]?.target.join(' ')}`);
  });
  checked.push(`${tag} ${name}`);
  for (const v of result) problems.push(`${tag} axe ${name}: ${v}`);
}

async function save(s, name, options = {}) {
  await s.page.waitForTimeout(500);
  await s.page.screenshot({ path: `${out}${name}`, fullPage: options.fullPage ?? false });
  console.log('saved', name);
  await axe(s, name);
}

async function allFollowUps(s, name, height = 950) {
  await open(s, '/follow-ups', height);
  await s.page.click('.segmented button >> nth=2');
  await s.page.waitForTimeout(800);
  if (name.endsWith('.png')) await save(s, name);
  else await axe(s, name);
}

// The texts the script searches for, per language; the sample data is the same, only in the instance's language.
const languages = {
  en: { locale: 'en-GB', dir: '', amended: 'information', history: 'pallet', template: 'Shift handover' },
  fi: { locale: 'fi-FI', dir: 'fi/', amended: 'tieto', history: 'lava', template: 'Vuoronvaihto' },
};

// The README set in one language: English into docs/screenshots/, Finnish into docs/screenshots/fi/ with the same
// file names. The accessibility checks of pages without a screenshot run in English only.
async function capture(base, lang) {
  const { locale, dir, ...t } = languages[lang];
  const en = lang === 'en';
  await mkdir(`${out}${dir}`, { recursive: true });

  // Light. The inbox of a warehouse employee, who has a handover to acknowledge and follow-ups.
  const oliver = await session(base, 'oliver@example.com', { locale });
  await open(oliver, '/', 1000);
  await save(oliver, `${dir}home.png`);
  await open(oliver, '/handovers/new', 1300);
  await save(oliver, `${dir}handover-new.png`);

  const supervisor = await session(base, 'supervisor@example.com', { locale });
  const waiting = await openFirst(supervisor, 'status=submitted', 1150);
  await save(supervisor, `${dir}handover-acknowledge.png`);
  await openFirst(supervisor, `q=${t.amended}`, 1300);
  await save(supervisor, `${dir}handover-amended.png`);
  await open(supervisor, `/history?q=${t.history}`, 1000);
  await save(supervisor, `${dir}history.png`);
  await allFollowUps(supervisor, `${dir}follow-ups.png`);

  const admin = await session(base, 'admin@example.com', { locale });
  await open(admin, '/admin/templates');
  const template = await admin.page.locator('a[href^="/admin/templates/"]:not([href$="/new"])', { hasText: new RegExp(`^\\s*${t.template}\\s*$`) }).first().getAttribute('href');
  await open(admin, template, 1100);
  await save(admin, `${dir}admin-template.png`);
  await open(admin, '/admin/audit', 950);
  await save(admin, `${dir}admin-audit.png`);
  await open(admin, '/admin/integrations', 950);
  await save(admin, `${dir}admin-integrations.png`);

  // Dark.
  const darkOliver = await session(base, 'oliver@example.com', { locale, colorScheme: 'dark' });
  await open(darkOliver, '/', 1000);
  await save(darkOliver, `${dir}home-dark.png`);
  if (en) {
    await open(darkOliver, '/handovers/new');
    await axe(darkOliver, 'new handover (dark)');
  }
  const dark = await session(base, 'supervisor@example.com', { locale, colorScheme: 'dark' });
  await open(dark, waiting, 1150);
  await save(dark, `${dir}handover-dark.png`);
  if (en) {
    await openFirst(dark, `q=${t.amended}`);
    await axe(dark, 'amended handover (dark)');
    await open(dark, `/history?q=${t.history}`, 1000);
    await axe(dark, 'history (dark)');
    await allFollowUps(dark, 'follow-ups (dark)');
    const darkAdmin = await session(base, 'admin@example.com', { colorScheme: 'dark' });
    for (const path of ['/admin/users', '/admin/settings', '/admin/integrations', '/admin/audit', template]) {
      await open(darkAdmin, path);
      await axe(darkAdmin, `${path} (dark)`);
    }

    // The sign-in page in both themes.
    for (const colorScheme of ['light', 'dark']) {
      const context = await (await browserFor('en-GB')).newContext({ ...desktop, colorScheme, bypassCSP: true });
      const page = await context.newPage();
      await page.goto(`${base}/login`);
      await axe({ page, tag: `[${base} anonymous ${colorScheme}]` }, 'login');
      await context.close();
    }
  }

  // Phone.
  const mobile = await session(base, 'supervisor@example.com', { device: phone, locale });
  await open(mobile, waiting);
  await save(mobile, `${dir}mobile-handover.png`);
}

await capture(enBase, 'en');

// Finnish: the README's Finnish images, then the whole set in Finnish.
if (fiBase) {
  const fiOliver = await session(fiBase, 'oliver@example.com', { locale: 'fi-FI' });
  await open(fiOliver, '/', 1000);
  await save(fiOliver, 'home-fi.png');
  const fi = await session(fiBase, 'supervisor@example.com', { locale: 'fi-FI' });
  await openFirst(fi, 'q=tieto', 1300);
  await save(fi, 'handover-fi.png');
  const fiDark = await session(fiBase, 'supervisor@example.com', { locale: 'fi-FI', colorScheme: 'dark' });
  await allFollowUps(fiDark, 'follow-ups-fi-dark.png');
  await capture(fiBase, 'fi');
}

for (const b of Object.values(browsers)) await b.close();
console.log(`\naxe-core checked ${checked.length} pages.`);
if (problems.length) {
  console.log('\nProblems:\n' + problems.join('\n'));
  process.exitCode = 1;
}

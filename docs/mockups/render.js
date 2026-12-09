// Renders docs/mockups/mockup.html into the README images in docs/images.
// Usage: node docs/mockups/render.js   (needs Playwright with Chromium)
const path = require('path');
const { chromium } = require('playwright');

const views = { hero: 'dock.png', themes: 'themes.png', widgets: 'widgets.png', settings: 'settings.png' };

(async () => {
  const browser = await chromium.launch();
  const page = await browser.newPage({ viewport: { width: 1280, height: 800 }, deviceScaleFactor: 2 });
  const file = 'file://' + path.join(__dirname, 'mockup.html');
  for (const [view, out] of Object.entries(views)) {
    await page.goto(`${file}?view=${view}`);
    await page.waitForSelector('body[data-ready="1"]');
    await page.evaluate(() => document.fonts.ready);
    const root = await page.$('#root');
    await root.screenshot({ path: path.join(__dirname, '..', 'images', out) });
    console.log('wrote docs/images/' + out);
  }
  await browser.close();
})();

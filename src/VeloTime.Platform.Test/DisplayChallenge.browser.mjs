// Opt-in: start DisplaySettingsBrowserHostTests first, then set DISPLAY_BROWSER_URL.
// PLAYWRIGHT_MODULE may point to an existing Playwright index.mjs; no install is performed.
import test from 'node:test';
import assert from 'node:assert/strict';

const base = process.env.DISPLAY_BROWSER_URL;
test('challenge panels cut the last places only, at every screen size', { skip: !base, timeout: 120000 }, async () => {
  const { chromium } = await import(process.env.PLAYWRIGHT_MODULE || 'playwright');
  const browser = await chromium.launch({ headless: true });
  try {
    for (const [width, height] of [[1920, 1080], [1366, 768], [1024, 768], [1080, 1920]]) {
      const page = await browser.newPage({ viewport: { width, height } });
      // Pages: ranking, goals, winners (24 riders in two columns), two columns, four panels.
      for (let screen = 0; screen < 5; screen++) {
        await page.goto(`${base}/d/sample-challenge/b/${screen}`);
        const panels = await page.locator('.vt-display-challenge').evaluateAll(elements => elements.map(panel => {
          const list = panel.querySelector('.vt-display-rows');
          if (!list) return null;
          const box = list.getBoundingClientRect();
          const rows = [...list.children].map(row => ({ rank: Number(row.firstElementChild.textContent), at: row.getBoundingClientRect() }));
          const inside = ({ at }) => at.left < box.right - 1 && at.right > box.left + 1 && at.top < box.bottom - 1;
          return {
            winners: panel.querySelectorAll('.vt-display-winner').length,
            shown: rows.filter(inside).map(row => row.rank),
            cut: rows.filter(row => inside(row) && row.at.bottom > box.bottom + 1).map(row => row.rank)
          };
        }));
        assert.ok(panels.length > 0);
        for (const panel of panels.filter(Boolean)) {
          const where = `${width}x${height}, page ${screen}: ${JSON.stringify(panel)}`;
          assert.ok(panel.shown.length > 0, where);
          assert.deepEqual(panel.shown, panel.shown.map((_, i) => panel.winners + 1 + i), where);
          assert.deepEqual(panel.cut, [], where);
        }
        if (width === 1920 && screen === 2) console.log(panels[0].shown.join(' '));
      }
      await page.close();
    }
  } finally {
    await browser.close();
  }
});

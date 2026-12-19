import test from 'node:test';
import assert from 'node:assert/strict';

const baseUrl = process.env.VELOTIMER_PUBLIC_STATISTICS_BROWSER_URL;

// Signed-in administrators also see facilities without statistics. Such a facility is never the default, and a
// facility or item change that leaves no item or facility selected shows a message instead of ending the circuit.
test('Results picks a configured default and survives incomplete picker changes', {
  skip: !baseUrl && 'Requires the dedicated Kestrel test harness URL.',
  timeout: 90_000
}, async () => {
  const { chromium } = await import(process.env.VELOTIMER_PLAYWRIGHT_MODULE || 'playwright');
  const browser = await chromium.launch({
    headless: true,
    ...(process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH
      ? { executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH } : {})
  });
  const page = await browser.newPage();
  const id = index => `${index.toString(16).padStart(8, '0')}-0000-0000-0000-000000000001`;
  const input = label => page.getByLabel(label, { exact: true });
  const choose = async (label, option) => {
    await input(label).locator('xpath=..').click();
    await page.getByRole('option', { name: option, exact: true }).click();
  };
  const scenario = async mode =>
    assert.equal((await page.request.post(`${baseUrl}/__test/scenario/${mode}`)).status(), 200);
  const alert = text => page.getByRole('alert').filter({ hasText: text }).waitFor({ timeout: 10_000 });
  try {
    await scenario('unconfigured-first');
    await page.goto(`${baseUrl}/results`);
    await page.waitForURL(url => new URL(url).pathname === `/results/${id(1)}/${id(3)}`, { timeout: 15_000 });
    assert.equal(await input('Facility').inputValue(), id(1));

    await scenario('no-lap');
    await page.goto(`${baseUrl}/results`);
    await page.getByRole('status').filter({ hasText: 'default public-results selection is unavailable' }).waitFor();
    // Zulu has no item known in this scenario: a message, not a failed circuit.
    await choose('Facility', 'Zulu');
    await alert('No configuration is available');
    assert.equal(await page.locator('#blazor-error-ui:visible').count(), 0);
    // The circuit still answers: an item change navigates.
    await choose('Statistics item', 'Sprint');
    await page.waitForURL(url => new URL(url).pathname === `/results/${id(2)}/${id(7)}`, { timeout: 10_000 });
    await alert('No configuration is available');

  } finally {
    await browser.close();
  }
});

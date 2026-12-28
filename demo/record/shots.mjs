// The still pictures of the README, from the running demo.
import { open, B, sleep } from './lib.mjs'
const { browser, page } = await open({ w: 1280, h: 760, dpr: 2 })
page.setDefaultTimeout(8000)
const go = async (u, ms = 2500) => { await page.goto(B + u); await sleep(ms) }
const shot = (n, clip) => page.screenshot({ path: `../../docs/media/${n}.png`, ...(clip ? { clip } : {}) })
const step = async (n, f) => { try { await f(); console.log('ok', n) } catch (e) { console.log('FAIL', n, e.message.split('\n')[0]) } }
await step('status', async () => { await go('/general/status'); await page.getByRole('button', { name: 'Check all' }).click(); await sleep(6000); await shot('status') })
await step('services', async () => { await go('/projects/acme-shop/services', 4000); await shot('services') })
await step('databases', async () => { await go('/projects/acme-shop/databases'); await shot('databases') })
// cut above the panel that prints the path of this repository
await step('ssh', async () => { await go('/general/hosts'); await shot('ssh', { x: 0, y: 0, width: 1280, height: 552 }) })
await step('db-viewer', async () => { await go('/projects/acme-shop/databases'); await page.getByText('Browse', { exact: true }).first().click(); await sleep(3000)
  await page.getByText('orders', { exact: true }).first().click(); await sleep(2500); await shot('db-viewer') })
await step('script-editor', async () => { await go('/projects/acme-shop/scripts/android-build/edit'); await shot('script-editor') })
await step('log-alerts', async () => { await go('/projects/acme-shop/logs/alerts', 3000); await shot('log-alerts') })
await browser.close()

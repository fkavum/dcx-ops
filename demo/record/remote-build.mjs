import { open, B, sleep, click, record, gif } from './lib.mjs'
import { execSync } from 'node:child_process'
try { execSync("docker exec dcxdemo-host-build sh -c 'pkill -f ios-build; sleep 1'") } catch {}
const { browser, page } = await open({ w: 1280, h: 760, dpr: 1, cursor: true })
// prep (not recorded): clear finished runs
await page.goto(B + '/projects/acme-shop/scripts/ios-build'); await sleep(2500)
const rf = page.getByRole('button', { name: 'Remove finished' })
if (await rf.count()) { await rf.click(); await sleep(800); const ok = page.getByRole('dialog').getByRole('button').last(); if (await ok.count()) await ok.click(); await sleep(1500) }
await page.goto(B + '/projects/acme-shop/scripts'); await sleep(2000)
await page.mouse.move(640, 300)
const r = record(page, 'frames-hero', 180)
await sleep(1200)
await click(page, page.getByText('Build the iOS app').first(), 1800)
await click(page, page.locator('label', { hasText: 'Notify me when it ends' }).first(), 900)
await click(page, page.getByRole('button', { name: 'Run', exact: true }), 1500)
const input = page.getByPlaceholder(/Send input/)
await input.scrollIntoViewIfNeeded(); await page.evaluate(() => document.querySelector('main, [class*=main]')?.scrollBy?.(0, 0))
await page.getByText('Password for the login keychain').first().waitFor({ timeout: 30000 }); await sleep(1500)
await click(page, page.locator('label', { hasText: /^Hidden$/ }).first(), 500)
await click(page, input, 400)
await page.keyboard.type('demo', { delay: 160 }); await sleep(500)
await click(page, page.getByRole('button', { name: 'Send', exact: true }), 7000)
await click(page, page.getByRole('button', { name: 'Fill the window' }), 9000)
await page.keyboard.press('Escape'); await sleep(1200)
// come back later: the run went on without the page
await click(page, page.getByRole('link', { name: 'General', exact: true }), 1200)
await click(page, page.getByRole('link', { name: 'Remote runs' }), 2200)
await click(page, page.getByText('Build the iOS app').first(), 6000)
const n = await r.stop(); console.log('frames', n, gif('frames-hero', '../../docs/media/remote-build.gif', { width: 1000, fps: 6 }))
await browser.close()

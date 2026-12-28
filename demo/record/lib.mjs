import { chromium } from 'playwright-core'
import fs from 'node:fs'
import { execFileSync } from 'node:child_process'
export const B = 'http://127.0.0.1:20790'
export const sleep = ms => new Promise(r => setTimeout(r, ms))
export async function open({ w = 1280, h = 800, dpr = 2, cursor = false } = {}) {
  const browser = await chromium.launch({ channel: 'chrome', headless: true })
  const ctx = await browser.newContext({ viewport: { width: w, height: h }, deviceScaleFactor: dpr, colorScheme: 'dark' })
  await ctx.addInitScript(c => {
    localStorage.setItem('mantine-color-scheme-value', 'dark')
    if (!c) return
    addEventListener('DOMContentLoaded', () => {
      const d = document.createElement('div')
      d.style.cssText = 'position:fixed;z-index:999999;width:18px;height:18px;border-radius:50%;background:rgba(255,255,255,.55);border:2px solid rgba(0,0,0,.6);pointer-events:none;transform:translate(-50%,-50%);left:-50px;top:-50px;transition:width .12s,height .12s,background .12s'
      document.body.appendChild(d)
      addEventListener('mousemove', e => { d.style.left = e.clientX + 'px'; d.style.top = e.clientY + 'px' }, true)
      addEventListener('mousedown', () => { d.style.width = d.style.height = '30px'; d.style.background = 'rgba(64,220,160,.8)' }, true)
      addEventListener('mouseup', () => setTimeout(() => { d.style.width = d.style.height = '18px'; d.style.background = 'rgba(255,255,255,.55)' }, 180), true)
    })
  }, cursor)
  const page = await ctx.newPage()
  return { browser, ctx, page }
}
// frame recorder: screenshots in a loop, real timing kept through a concat list
export function record(page, dir, interval = 200) {
  fs.rmSync(dir, { recursive: true, force: true }); fs.mkdirSync(dir, { recursive: true })
  let on = true, paused = false; const frames = []
  const loop = (async () => {
    let i = 0
    while (on) {
      const t = Date.now()
      if (!paused) { const f = `${dir}/f${String(i++).padStart(5, '0')}.jpg`
        try { await page.screenshot({ path: f, type: 'jpeg', quality: 92 }); frames.push({ f, t }) } catch {} }
      await sleep(Math.max(10, interval - (Date.now() - t)))
    }
  })()
  return { cut(ms) { frames.push({ cut: ms }) }, pause() { paused = true; frames.push({ gap: true }) }, resume() { paused = false },
    async stop() { on = false; await loop
      let s = ''
      for (let k = 0; k < frames.length; k++) { const a = frames[k]; if (!a.f) continue
        const b = frames[k + 1]; let d = b && b.f ? (b.t - a.t) / 1000 : (b && b.gap ? 0.8 : 1.5)
        s += `file '${a.f.split('/').pop()}'\nduration ${Math.min(d, 1.2).toFixed(3)}\n` }
      const last = frames.filter(x => x.f).pop(); s += `file '${last.f.split('/').pop()}'\n`
      fs.writeFileSync(`${dir}/list.txt`, s); return frames.filter(x => x.f).length } }
}
export function gif(dir, out, { width = 1000, fps = 8, colors = 128 } = {}) {
  execFileSync('ffmpeg', ['-y', '-loglevel', 'error', '-f', 'concat', '-safe', '0', '-i', `${dir}/list.txt`, '-vf',
    `fps=${fps},scale=${width}:-1:flags=lanczos,split[a][b];[a]palettegen=max_colors=${colors}:stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=5:diff_mode=rectangle`, out])
  return (fs.statSync(out).size / 1e6).toFixed(2) + ' MB'
}
// move the fake cursor, then click
export async function click(page, loc, wait = 700) {
  const b = await loc.boundingBox(); const x = b.x + b.width / 2, y = b.y + b.height / 2
  await page.mouse.move(x, y, { steps: 14 }); await sleep(250); await page.mouse.down(); await sleep(90); await page.mouse.up(); await sleep(wait)
}

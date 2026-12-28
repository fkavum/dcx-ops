// Runs a few things through the API of the demo, so that Jobs, Remote runs, dumps and backups are not empty.
import { copyFileSync, readFileSync, writeFileSync } from 'node:fs'
import { dirname, join } from 'node:path'

const api = process.argv[2]
const dumps = '/tmp/dcxdemo/data/dumps'
const wait = (ms) => new Promise((done) => setTimeout(done, ms))

async function call(method, path, body) {
  const answer = await fetch(api + path, { method, headers: { 'content-type': 'application/json' }, body: body && JSON.stringify(body) })
  const text = await answer.text()
  if (!answer.ok) throw new Error(`${method} ${path}: ${answer.status} ${text}`)
  return text ? JSON.parse(text) : null
}
async function ended(job) {
  for (let i = 0; i < 180; i++) {
    const now = await call('GET', `/jobs/${job.id}`)
    if (now.endedAt) return now
    await wait(500)
  }
  throw new Error(`${job.title} does not end`)
}
const run = (script, args = {}, project = 'acme-shop') => call('POST', '/scripts/run', { project, script, args })
const say = (text) => console.log(`    ${text}`)

// Remote runs first: they go on by themselves.
say('remote runs: the Android app, which goes on, a cache run, and the iOS app with a wrong password')
await run('android-build', { 'Keystore password': 'demo' })
await run('warm-cache')
await run('ios-build', { 'Keychain password': 'wrong' })

say('scripts')
const scripts = [
  await run('unit-tests'), await run('e2e-tests'), await run('build-images', { Services: 'web\napi' }), await run('deploy-dev', { Services: 'api' }),
  await run('sales-report'), await run('migrate-prod', { 'Dry run': 'true' }), await run('vouchers', { 'How many': '8', Percent: '15' }),
  await run('tag-release', { Version: '4.13.0', Notes: 'Reviews\nFaster search', 'Dry run': 'true' }),
  await run('check-everything', {}, null), await run('disk-prod', {}, null), await run('new-post', { Title: 'How we pack' }, 'acme-blog'),
]
await Promise.all(scripts.map((started) => ended(started.job)))

say('dumps')
for (const [target, upload] of [['shop-local', false], ['shop-local', true], ['shop-dev', true]]) await ended(await call('POST', '/mysql/dump', { target, upload }))

say('a restore: the dump of dev next to the local database')
const fromDev = (await call('GET', '/mysql/dumps')).find((dump) => dump.origin?.target === 'shop-dev')
await ended(await call('POST', '/mysql/restore', { source: 'local', file: fromDev.file, target: 'shop-local', database: 'acme_shop_from_dev', confirm: 'acme_shop_from_dev' }))

say('backups of the last weeks')
await call('POST', '/mysql/backups/shop-prod/run')
let backup
for (let i = 0; i < 120 && !backup?.last; i++) {
  await wait(1000)
  backup = (await call('GET', '/mysql/backups')).targets.find((target) => target.target === 'shop-prod')
}
const last = backup.last?.parts[0]?.file
if (!last) throw new Error(`the backup did not work: ${JSON.stringify(backup.last)}`)
// The one that was just made, again under earlier dates: then the page shows what the rules keep.
await ended(await call('POST', '/mysql/bucket/download', { file: last }))
const details = JSON.parse(readFileSync(join(dumps, `${last}.json`), 'utf8'))
const at = new Date(details.takenAt)
for (const days of [1, 2, 3, 4, 5, 6, 8, 9, 10, 15, 16, 22, 45, 80]) {
  const then = new Date(at - days * 86400000)
  const stamp = then.toISOString().replace(/[-:]/g, '').replace('T', '_').slice(0, 15)
  const file = join(dirname(last), `acme_shop_prod_${stamp}Z.sql.gz`)
  copyFileSync(join(dumps, last), join(dumps, file))
  writeFileSync(join(dumps, `${file}.json`), JSON.stringify({ ...details, takenAt: then.toISOString() }, null, 2))
  await ended(await call('POST', '/mysql/bucket/upload', { file }))
  if (days > 2) await call('DELETE', `/mysql/dumps?file=${encodeURIComponent(file)}`)
}

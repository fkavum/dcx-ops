// Pretends to be the services of Acme Shop: log lines like those of real ones, and an HTTP port that answers.
//   node acme.mjs web|api|worker [more…]
// PORT: answer HTTP there. LOG_DIR: also write <service>-<yyyy-MM-dd>.log. QUIET: nothing on the console. DEMO_ENV: local | dev | prod | blog.
import { appendFileSync, mkdirSync } from 'node:fs'
import { createServer } from 'node:http'

const env = process.env.DEMO_ENV ?? 'local'
const { PORT, LOG_DIR, QUIET } = process.env
const services = process.argv.slice(2)
const pace = { local: 1, dev: 1.3, prod: 0.6, blog: 2.5 }[env] ?? 1

const int = (from, to) => from + Math.floor(Math.random() * (to - from + 1))
const pick = (list) => list[int(0, list.length - 1)]
/** [[weight, make], …] */
function weighted(list) {
  let at = Math.random() * list.reduce((sum, [weight]) => sum + weight, 0)
  return (list.find(([weight]) => (at -= weight) < 0) ?? list[0])[1]()
}
const two = (n) => String(n).padStart(2, '0')
const day = (d) => `${d.getFullYear()}-${two(d.getMonth() + 1)}-${two(d.getDate())}`
const time = (d) => `${two(d.getHours())}:${two(d.getMinutes())}:${two(d.getSeconds())}.${String(d.getMilliseconds()).padStart(3, '0')}`
const id = () => Math.random().toString(16).slice(2, 8)
const money = () => (int(900, 24000) / 100).toFixed(2)
const order = () => int(48000, 52000)

const colours = { DEBUG: 90, INFO: 32, WARN: 33, ERROR: 31 }
const products = ['trail-runner-2', 'linen-shirt', 'ceramic-mug', 'desk-lamp-oak', 'wool-beanie', 'canvas-tote', 'steel-bottle', 'rain-jacket']
const phones = ['Mozilla/5.0 (iPhone; CPU iPhone OS 18_2)', 'Mozilla/5.0 (Macintosh; Intel Mac OS X 14_6)', 'Mozilla/5.0 (Linux; Android 15; Pixel 9)', 'Mozilla/5.0 (Windows NT 10.0; Win64)', 'AcmeShop-iOS/4.12.0', 'AcmeShop-Android/4.12.0']
const visitor = () => pick(['192.0.2.', '198.51.100.', '203.0.113.']) + int(2, 250) // addresses reserved for examples

const access = (method, path, status, size, ms) => ({ plain: `${visitor()} "${method} ${path} HTTP/2" ${status} ${size} ${ms}ms "${pick(phones)}"`, level: status >= 500 ? 'ERROR' : status >= 400 ? 'WARN' : 'INFO' })
const line = (level, text, more = []) => ({ level, text, more })

const web = () => env === 'blog'
  ? weighted([
      [10, () => access('GET', pick(['/', '/posts/how-we-pack', '/posts/summer-sale', '/feed.xml', '/about']), 200, int(2000, 30000), int(2, 40))],
      [1, () => access('GET', '/wp-login.php', 404, 162, 1)],
    ])
  : weighted([
      [12, () => access('GET', `/products/${pick(products)}`, 200, int(9000, 32000), int(8, 90))],
      [8, () => access('GET', pick(['/', '/cart', '/search?q=lamp', '/search?q=rain+jacket', '/category/outdoor', '/account/orders']), 200, int(5000, 48000), int(6, 120))],
      [8, () => access('GET', `/assets/${pick(['app', 'framework', 'checkout'])}.${id()}.${pick(['js', 'css'])}`, 304, 0, int(1, 3))],
      [4, () => access('POST', pick(['/cart/items', '/checkout', '/login']), pick([200, 200, 201, 302]), int(200, 1800), int(30, 240))],
      [1.2, () => access('GET', pick(['/products/retired-item', '/favicon.png', '/old-sale']), 404, 1531, int(2, 8))],
      [0.4, () => access('POST', '/checkout', 502, 312, 5003)],
    ])

const request = (method, path, status, ms) => line(status >= 500 ? 'ERROR' : 'INFO', `[${id()}] ${method} ${path} ${status} ${ms}ms user=${int(1000, 9999)}`)
const api = () => weighted([
  [10, () => request('GET', `/v1/products/${pick(products)}`, 200, int(4, 60))],
  [6, () => request('GET', pick(['/v1/cart', '/v1/me', '/v1/orders?page=1', '/v1/search?q=lamp&limit=24']), 200, int(8, 140))],
  [3, () => line('INFO', `[${id()}] order ${order()} created total=${money()} EUR items=${int(1, 6)} voucher=${pick(['none', 'none', 'WELCOME10', 'SUMMER26'])}`)],
  [2, () => line('INFO', `[${id()}] payment captured order=${order()} provider=${pick(['card', 'paypal', 'applepay'])} ${int(180, 900)}ms`)],
  [2, () => line('DEBUG', `cache ${pick(['hit', 'hit', 'hit', 'miss'])} key=product:${pick(products)} ttl=${int(5, 300)}s`)],
  [1, () => line('WARN', `slow query ${int(620, 1900)}ms: SELECT * FROM orders WHERE user_id = ? ORDER BY created_at DESC LIMIT 50`)],
  [0.6, () => line('WARN', `stock is low: ${pick(products)} has ${int(1, 4)} left`)],
  [0.7, () => line('ERROR', `[${id()}] payment failed order=${order()}: PaymentGatewayTimeout, no answer after 5000ms`, [
    '    at PaymentGateway.capture (src/payments/gateway.ts:118:11)',
    '    at async CheckoutService.pay (src/checkout/service.ts:64:5)',
    '    at async POST /v1/orders (src/routes/orders.ts:41:20)',
  ])],
])

const worker = () => weighted([
  [6, () => line('INFO', `job=send-receipt order=${order()} done in ${int(90, 420)}ms`)],
  [4, () => line('INFO', `job=resize-image product=${pick(products)} 3 sizes done in ${int(400, 1600)}ms`)],
  [3, () => line('INFO', `job=index-product product=${pick(products)} done in ${int(20, 90)}ms`)],
  [2, () => line('DEBUG', `queue depth receipts=${int(0, 9)} images=${int(0, 24)} index=${int(0, 5)}`)],
  [1, () => line('WARN', `job=sync-stock retry ${int(1, 3)}/5: warehouse answered 429, waiting ${int(2, 30)}s`)],
  [0.4, () => line('ERROR', `job=send-receipt order=${order()} failed: SMTP 451 mailbox busy, back in the queue`)],
])

const kinds = { web: [web, 900], api: [api, 750], worker: [worker, 1500] }

function write(service, entry) {
  const now = new Date()
  const { level, text, more = [], plain } = entry
  const make = (colour) => plain
    ? `${time(now)} ${colour && level !== 'INFO' ? `\x1b[${colours[level]}m${plain}\x1b[0m` : plain}`
    : [`${time(now)} ${colour ? `\x1b[${colours[level]}m${level.padEnd(5)}\x1b[0m` : level.padEnd(5)} ${text}`, ...more].join('\n')
  if (!QUIET) console.log(make(true))
  if (LOG_DIR) appendFileSync(`${LOG_DIR}/${service}-${day(now)}.log`, make(false) + '\n')
}

function run(service) {
  const [make, every] = kinds[service] ?? process.exit(2)
  write(service, line('INFO', `acme-${service} 4.12.0 starting, environment=${env}`))
  if (PORT) write(service, line('INFO', `listening on :${PORT}`))
  const next = () => {
    write(service, make())
    // Now and then a few lines at once, like real traffic.
    setTimeout(next, Math.random() < 0.25 ? int(5, 60) : every * pace * (0.4 + Math.random() * 1.4))
  }
  setTimeout(next, 400)
}

if (LOG_DIR) mkdirSync(LOG_DIR, { recursive: true })
if (PORT) {
  const answer = (response, status, body, type = 'application/json') => {
    response.writeHead(status, { 'content-type': type })
    response.end(typeof body === 'string' ? body : JSON.stringify(body))
  }
  createServer((request, response) => {
    const path = new URL(request.url, 'http://x').pathname
    if (path === '/ws') return answer(response, 400, { error: 'a WebSocket is expected here' })
    // Down on purpose, so that a Status page also has something red.
    if (path === '/search/health') return answer(response, 503, { status: 'down', reason: 'the index is being rebuilt' })
    if (path.endsWith('/health')) return answer(response, 200, { status: 'ok', version: '4.12.0', environment: env })
    answer(response, 200, `<!doctype html><title>Acme</title><h1>Acme ${env === 'blog' ? 'Blog' : 'Shop'}</h1><p>${env}</p>`, 'text/html')
  }).listen(Number(PORT))
}
services.forEach(run)
for (const signal of ['SIGTERM', 'SIGINT']) process.on(signal, () => {
  services.forEach((service) => write(service, line('INFO', `${signal} received, shutting down`)))
  process.exit(0)
})

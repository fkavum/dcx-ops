#!/usr/bin/env node
// Looks for things of yours in the files that git would publish: names, hosts, addresses, folders and passwords. Run it before a commit:
//
//   node dcx-ops-manager/tools/check-public.mjs
//
// The words are not in this repository. They are taken, each time, from the config of this PC, its projects, this computer and git, and from
// config/private-words.local.txt (git-ignored; one on each line, # for comments) for what none of these knows. Common words that happen to be
// among them are listed in check-public.allow.txt next to this file. Exit code: 0 clean, 1 something was found, 2 it could not run.

import { execFileSync } from 'node:child_process'
import { existsSync, readdirSync, readFileSync } from 'node:fs'
import { homedir, hostname, userInfo } from 'node:os'
import { basename, dirname, isAbsolute, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const tools = dirname(fileURLToPath(import.meta.url))
const root = resolve(tools, '../..')
const configFile = process.env.DCX_OPS_CONFIG ? resolve(process.env.DCX_OPS_CONFIG) : join(root, 'config/local.config.json')
const configFolder = dirname(configFile)
const wordsFile = join(configFolder, 'private-words.local.txt')

if (process.argv.length > 2) {
  console.log('usage: node check-public.mjs\n\nSearches the files git would publish for words of this PC and its config. DCX_OPS_CONFIG: another config file.')
  process.exit(process.argv.includes('--help') || process.argv.includes('-h') ? 0 : 2)
}

const fail = (message) => {
  console.error(`error: ${message}`)
  process.exit(2)
}

// ---- reading

/** JSON with comments and trailing commas, as the app reads it. */
function parse(file) {
  const text = readFileSync(file, 'utf8').replace(/^\uFEFF/, '')
  const plain = text
    .replace(/("(?:[^"\\]|\\.)*")|\/\/[^\n]*|\/\*[\s\S]*?\*\//g, (_, string) => string ?? '')
    .replace(/("(?:[^"\\]|\\.)*")|,(?=\s*[}\]])/g, (_, string) => string ?? '')
  try {
    return JSON.parse(plain)
  } catch (e) {
    fail(`${file} cannot be read: ${e.message}`)
  }
}

const lines = (file) => (existsSync(file) ? readFileSync(file, 'utf8').split(/\r?\n/).map((line) => line.trim()).filter((line) => line && !line.startsWith('#')) : [])
const list = (value) => (Array.isArray(value) ? value : [])
const git = (...args) => {
  try {
    return execFileSync('git', args, { cwd: root, encoding: 'utf8', maxBuffer: 64 * 1024 * 1024 })
  } catch {
    return ''
  }
}

// ---- the words, each with where it is from

const allowed = new Set(lines(join(tools, 'check-public.allow.txt')).map((word) => word.toLowerCase()))
const words = new Map()
function add(from, ...values) {
  for (const value of values.flat()) {
    const word = typeof value === 'string' ? value.trim() : ''
    // Two letters, and numbers like a port, are in everything.
    if (word.length < 3 || (/^[\d.]*$/.test(word) && !isAddress(word) && !isSecret(from)) || word.includes('CHANGE_ME') || allowed.has(word.toLowerCase()) || words.has(word.toLowerCase())) continue
    words.set(word.toLowerCase(), { word, from })
  }
}
const isSecret = (from) => /password|value of|S3 key|notification secret/.test(from)
const isAddress = (text) => /^\d+\.\d+\.\d+\.\d+$/.test(text) && !text.startsWith('127.') && text !== '0.0.0.0'

/** "https://api.shop.example/x" and "api.shop.example:80": the host, and the domain it belongs to. */
function addAddress(from, value) {
  const host = /^(?:[a-z]+:\/\/)?(?:[^@/]*@)?([^:/?#]+)/i.exec(value ?? '')?.[1]
  if (!host) return
  add(from, host)
  if (!/^[\d.]+$/.test(host) && host.split('.').length > 2) add(from, host.split('.').slice(-2).join('.'))
}

/** Folders and files of a path, without what is a placeholder or a wildcard. */
const parts = (path) => (path ?? '').split(/[\\/]/).filter((part) => part && !/[*?%{}~]/.test(part)).flatMap((part) => [part, part.replace(/\.[a-z0-9]{1,5}$/i, '')])

function addRepos(from, repos) {
  for (const { folder, url } of list(repos)) {
    add(`${from}, repository`, parts(folder))
    const path = /^(?:[a-z+]+:\/\/)?(?:[^/]*?[:/])?(.*?)(?:\.git)?$/i.exec(url ?? '')?.[1]
    add(`${from}, repository`, parts(path))
    if (/[@:]/.test(url ?? '')) addAddress(`${from}, repository`, url)
  }
}

function addScripts(from, scripts) {
  for (const { id, name, path, windowsPath, workingDirectory, env } of list(scripts)) {
    add(`${from}, script`, id, name, parts(path), parts(windowsPath), parts(workingDirectory))
    addSecrets(`${from}, script ${id}`, env)
  }
}

const addSecrets = (from, env) => Object.entries(env ?? {}).forEach(([name, value]) => String(value).length >= 6 && add(`${from}, value of ${name}`, value))

function addProject(project, id) {
  const from = `project ${id}`
  add(from, id, project.name, parts(project.rootPath))
  add(`${from}, database`, list(project.databases))
  for (const environment of list(project.environments)) {
    add(`${from}, environment`, environment.name)
    for (const { url, address } of list(environment.endpoints)) addAddress(`${from}, endpoint`, url ?? address)
  }
  for (const service of list(project.services)) {
    add(`${from}, service`, service.name)
    for (const place of list(service.environments)) {
      add(`${from}, container`, place.container)
      for (const source of list(place.logSources)) add(`${from}, log source`, source.container, parts(source.path))
    }
    for (const start of list(service.start)) {
      add(`${from}, start`, start.compose?.projectName, start.compose?.service, parts(start.compose?.workingDirectory), parts(start.command?.workingDirectory))
      addSecrets(from, start.compose?.env)
      addSecrets(from, start.command?.env)
    }
  }
  for (const mode of list(project.modes)) {
    const launcher = mode.start?.launcher
    if (launcher) add(`${from}, launcher`, list(launcher.runArgs), list(launcher.addArgs), list(launcher.markerFiles), list(launcher.dropLines), launcher.endLine, launcher.windowsEndLine, launcher.sharedService, launcher.outputFolder)
  }
  addScripts(from, project.scripts)
  addRepos(from, project.repos)
}

function readConfig() {
  const config = parse(configFile)
  const projectsRoot = (config.projectsRoot ?? '').replace(/^~(?=$|[\\/])/, homedir())
  add('projects root', isAbsolute(projectsRoot) ? projectsRoot : '')
  for (const host of list(config.hosts).filter(({ kind }) => kind !== 'local')) {
    add('host', host.name, host.sshAlias, host.user)
    addAddress('host', host.address)
    add('host, key', host.key)
  }
  for (const target of list(config.mysqlTargets)) {
    add('database target', target.name, target.container, target.database, target.server, target.user)
    addAddress('database target', target.address)
    add('database password', target.password?.length >= 6 ? target.password : '')
  }
  if (config.s3) {
    addAddress('S3', config.s3.endpoint)
    add('S3', config.s3.bucket, config.s3.prefix)
    add('S3 key', config.s3.accessKey, config.s3.secretKey)
  }
  for (const { botToken, chatId, webhookUrl } of list(config.notifications?.channels)) add('notification secret', botToken, chatId, webhookUrl, webhookUrl?.split('/').pop())
  add('ssh', config.ssh?.defaultKey)
  addScripts('general', config.general?.scripts)
  addRepos('general', config.general?.repos)

  // The files of all projects, also of one that is not in the list any more.
  const files = new Map()
  const folder = join(configFolder, 'projects')
  if (existsSync(folder)) for (const name of readdirSync(folder)) if (name.endsWith('.json')) files.set(basename(name, '.json'), join(folder, name))
  for (const entry of list(config.projects)) {
    if (entry.name || entry.services) addProject(entry, entry.id) // the version that had everything in one file
    if (!entry.file) continue
    const path = join(projectsRoot, entry.file)
    const file = /\.jsonc?$/i.test(path) ? path : join(path, 'dcx-ops.project.json')
    if (existsSync(file)) files.set(entry.id, file)
  }
  for (const [id, file] of files) addProject(parse(file), id)
}

if (existsSync(configFile)) readConfig()
else console.error(`note: there is no ${configFile}, so only this computer, git and your own list are looked at.`)
add('this computer', userInfo().username, homedir(), hostname().replace(/\.local$/, ''))
add('git', git('config', 'user.name'), git('config', 'user.email'))
add('private-words.local.txt', lines(wordsFile))

// ---- searching

const escape = (word) => word.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
/** Whole words: "shop" is not in "workshop", but it is in "shop-web", "shop_db" and "Shop2". A secret is searched anywhere, but one of digits only is a word, too. */
const end = (word) => (/[a-z]$/i.test(word) ? '(?![a-z])' : /\d$/.test(word) ? '(?!\\d)' : '')
const patterns = [...words.values()].map(({ word, from }) => ({
  word, from, pattern: isSecret(from) && !/^\d+$/.test(word) ? new RegExp(escape(word)) : new RegExp(`(?<![a-z0-9])${escape(word)}${end(word)}`, 'i'),
}))
/** Independent of any config: what only a real setup has. */
const shapes = [
  { from: 'home folder', pattern: /(?:\/Users\/|\/home\/|[A-Z]:\\+Users\\+)(?!me\b|you\b|user\b|name\b|x\b|My Name\b|Jürgen\b|J\$\()[\w.-]+/ }, // made-up ones
  { from: 'private key', pattern: /-----BEGIN [A-Z ]*PRIVATE KEY-----\s*(?:\\n)?[A-Za-z0-9+/=]{40,}/ },
]

const published = git('ls-files', '-co', '--exclude-standard', '-z').split('\0').filter(Boolean)
if (published.length === 0) fail('git lists no files here')
let found = 0
const report = (file, line, from, text) => {
  found++
  console.log(`${file}${line ? `:${line}` : ''}  ${from}: ${isSecret(from) ? '(not shown)' : text}`)
}

for (const file of published) {
  const path = join(root, file)
  if (!existsSync(path)) continue // deleted, not committed yet
  for (const { word, from, pattern } of patterns) if (pattern.test(file)) report(file, 0, from, word)
  const content = readFileSync(path)
  if (content.includes(0)) continue
  content.toString('utf8').split('\n').forEach((line, index) => {
    for (const { word, from, pattern } of patterns) if (pattern.test(line)) report(file, index + 1, from, word)
    for (const { from, pattern } of shapes) {
      const match = pattern.exec(line)
      if (match) report(file, index + 1, from, from === 'private key' ? '' : match[0])
    }
  })
}

console.log(found === 0 ? `Clean: ${published.length} files, ${words.size} words.` : `\n${found} found in ${published.length} files with ${words.size} words. A common word? Add it to check-public.allow.txt.`)
process.exit(found === 0 ? 0 : 1)

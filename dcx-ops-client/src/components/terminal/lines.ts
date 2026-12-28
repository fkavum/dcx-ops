// Reads the stream of a log into lines. Twins in the backend: Features/Logs/FileOutput.cs (marks), LineReader.cs (LogText.StampLength).

export interface LogLine {
  /** Counts up; lines that were loaded afterwards from before the first one have smaller ones. */
  seq: number
  /** With its colours, without other escape sequences and without the time that docker put in front. */
  raw: string
  /** Without colours: what is searched. */
  text: string
  /** "2026-01-02T03:04:05.123456789Z", of a container. */
  stamp?: string
  /** Of a file: which, and where the line begins in it. */
  file?: string
  offset: number
  /** In the file, with the line break. */
  bytes: number
  /** Not from the log: a headline or a remark of the app. */
  note?: boolean
}

export const STAMP_LENGTH = 30
/** Longer lines are cut: a terminal would need thousands of rows for them. */
const MAX_LENGTH = 10_000
const MARK = '\x1b]7777;'

const isAscii = (text: string) => !/[^\x00-\x7f]/.test(text) // oxlint-disable-line no-control-regex
const encoder = new TextEncoder()
const bytesOf = (text: string) => (isAscii(text) ? text.length : encoder.encode(text).length)

// Everything but colours ("ESC [ … m"), which stay: cursor movements would tear the lines apart, and titles are not for here.
const otherEscapes = /\x1b(?:\[[0-?]*[ -/]*[@-ln-~]|\][^\x07\x1b]*(?:\x07|\x1b\\)?|[PX^_][^\x1b]*(?:\x1b\\)?|[()#%].|[^[\]PX^_()#%])|[\x00-\x08\x0b\x0c\x0e-\x1a\x1c-\x1f\x7f]/g // oxlint-disable-line no-control-regex
const colours = /\x1b\[[0-9;:]*m/g // oxlint-disable-line no-control-regex

const isStamp = (text: string) => text.length > STAMP_LENGTH && text[4] === '-' && text[10] === 'T' && text[19] === '.' && text[STAMP_LENGTH - 1] === 'Z'

/** A line as it is shown and searched. */
export function toLine(seq: number, content: string, stamped: boolean): LogLine {
  const bytes = bytesOf(content) + 1
  const stamp = stamped && isStamp(content) ? content.slice(0, STAMP_LENGTH) : undefined
  let raw = stamp ? content.slice(STAMP_LENGTH + 1) : content
  if (raw.length > MAX_LENGTH) raw = `${raw.slice(0, MAX_LENGTH)}… (${Math.round((raw.length - MAX_LENGTH) / 1024)} KB more in this line)`
  if (raw.endsWith('\r')) raw = raw.slice(0, -1)
  // Of a line that was written over only the last version.
  if (raw.includes('\r')) raw = raw.slice(raw.lastIndexOf('\r') + 1)
  let text = raw
  if (raw.includes('\x1b') || !isPlain(raw)) {
    raw = raw.replace(otherEscapes, '').replace(/\x1b$/, '') // oxlint-disable-line no-control-regex
    text = raw.includes('\x1b') ? raw.replace(colours, '').replaceAll('\x1b', '') : raw
  }
  const note = content.startsWith('\x1b[90m') && (text.startsWith('==> ') || (text.startsWith('[') && text.endsWith(']')))
  return { seq, raw, text, stamp, offset: 0, bytes, note: note || undefined }
}

const isPlain = (text: string) => !/[\x00-\x08\x0b-\x1f\x7f]/.test(text) // oxlint-disable-line no-control-regex

/** Cuts the bytes of a stream into lines, and keeps track of where they are in their file. */
export class LineParser {
  private decoder = new TextDecoder()
  private rest = ''
  private file: string | undefined
  private offset = 0
  private readonly stamped: boolean
  private seq = 0

  constructor(stamped: boolean) {
    this.stamped = stamped
  }

  reset() {
    this.decoder = new TextDecoder()
    this.rest = ''
    this.file = undefined
  }

  /** What came after the last line break, when it has to be shown although it is not finished. */
  get unfinished() {
    return this.rest.startsWith(MARK) ? this.rest.slice(this.rest.indexOf('\x07') + 1) : this.rest
  }

  read(data: Uint8Array | string): LogLine[] {
    const text = this.rest + (typeof data === 'string' ? data : this.decoder.decode(data, { stream: true }))
    const lines: LogLine[] = []
    let start = 0
    for (let end = text.indexOf('\n'); end >= 0; end = text.indexOf('\n', start)) {
      lines.push(this.next(text.slice(start, end)))
      start = end + 1
    }
    this.rest = text.slice(start)
    // A line without an end must not grow for ever.
    if (this.rest.length > 4 * 1024 * 1024) this.rest = this.rest.slice(0, 64 * 1024)
    return lines
  }

  private next(content: string): LogLine {
    // A mark is where a piece of the file begins, which may be in the middle of a line.
    let begun = 0
    for (let at = content.indexOf(MARK); at >= 0; at = content.indexOf(MARK, at)) {
      const end = content.indexOf('\x07', at)
      const semicolon = content.indexOf(';', at + MARK.length)
      if (end < 0 || semicolon < 0) break
      this.offset = Number(content.slice(at + MARK.length, semicolon))
      this.file = content.slice(semicolon + 1, end)
      content = content.slice(0, at) + content.slice(end + 1)
      begun = bytesOf(content.slice(0, at))
    }
    const line = toLine(this.seq++, content, this.stamped)
    if (this.file !== undefined && !line.note) {
      line.file = this.file
      line.offset = this.offset - begun
      this.offset = line.offset + line.bytes
    }
    return line
  }
}

const pad = (value: number, length = 2) => String(value).padStart(length, '0')

/** "06-01 14:03:12.123", by the clock of this PC. */
export function formatStamp(stamp: string) {
  const time = new Date(stamp.slice(0, 23) + 'Z')
  return `${pad(time.getMonth() + 1)}-${pad(time.getDate())} ${pad(time.getHours())}:${pad(time.getMinutes())}:${pad(time.getSeconds())}.${stamp.slice(20, 23)}`
}

export const SHOWN_STAMP_LENGTH = 19 // with the space behind it

const written = /\b\d{4}[-/.]\d\d[-/.]\d\d[T ]\d\d:\d\d(?::\d\d)?|\b\d\d:\d\d:\d\d\b/

/** The time in one of the first lines: that of docker, or what looks like one in the text, as it is written there. */
export function findTime(lines: Iterable<LogLine>): string | undefined {
  let left = 20
  for (const line of lines) {
    if (line.note) continue
    if (line.stamp) return formatStamp(line.stamp).slice(0, 14)
    const found = written.exec(line.text.slice(0, 200))
    if (found) return found[0].replace('T', ' ')
    if (--left === 0) return undefined
  }
  return undefined
}

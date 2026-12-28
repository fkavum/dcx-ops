import { findTime, formatStamp, LineParser, SHOWN_STAMP_LENGTH, toLine, type LogLine } from './lines'
import { MAX_MATCHES, PaneView, type SearchState } from './PaneView'
import type { Terminal } from '@xterm/xterm'

export type FilterMode = 'all' | 'only' | 'hide'

/** Where in the log the first loaded line is. Twin of LogCursor in Features/Logs/LogHistory.cs. */
export interface LogCursor {
  stamp?: string
  file?: string
  offset: number
  have: number
}

/** Twin of LogPart there. */
export interface LogPart {
  lines: string[]
  file: string | null
  offset: number
  atStart: boolean
}

export interface LoadedInfo {
  lines: number
  /** Shown, after the filter. */
  shown: number
  /** Of the first line; undefined when it cannot be recognised. */
  since?: string
  /** Older lines had to go, so that the pane does not grow for ever. */
  dropped: boolean
  /** Older lines can be loaded. */
  more: boolean
  /** There is no room for them. */
  full: boolean
}

/** Rows of about 100 characters that are kept while a log goes on. Loading older lines on purpose raises it, up to the second. */
const KEEP = 50_000
const KEEP_AT_MOST = 100_000
/** Rows of the terminal for each of them: a narrow pane needs more. Memory goes by these, about 4 KB each in a wide one. */
const ROWS = 1.2
/** Dropped in blocks: the arrays move. */
const DROP_BLOCK = 2000
/** Written to the terminal at once, so that the page stays quick. */
const WRITE_CHUNK = 100_000
/** A line that does not end is shown anyway after this time. */
const UNFINISHED_MS = 700
const SEPARATOR = '\x1b[90m⋯\x1b[0m\r\n'

/** Cells, about: characters of East Asia and emojis take two. */
const widthOf = (text: string) => [...text.replace(/\x1b\[[0-9;:]*m/g, '')].reduce((width, sign) => width + (sign > '\u10ff' && /[\u1100-\u115f\u2e80-\ua4cf\uac00-\ud7a3\uf900-\ufaff\ufe30-\ufe6f\uff00-\uff60\u{1f300}-\u{1faff}\u{20000}-\u{3fffd}]/u.test(sign) ? 2 : 1), 0) // oxlint-disable-line no-control-regex

const costOf = (line: LogLine) => 1 + Math.floor(line.raw.length / 100)

/**
 * The lines of a log. They are kept here and the terminal only shows them, so that they can be filtered, and older ones put in front, without
 * asking the stream again.
 */
export class LogView extends PaneView {
  private readonly parser: LineParser
  private lines: LogLine[] = []
  private cost = 0
  private limit = KEEP
  private dropped = false
  private atStart = false
  /** Of lines that were cleared: loading older ones goes on from there. */
  private edge: LogCursor | undefined

  /** The matches: number of the line, and which one in the line. In the order of the log. */
  private matchSeqs: number[] = []
  private matchOrdinals: number[] = []

  private mode: FilterMode = 'all'
  private context = 0
  private withTimes = false

  /** What was written to the terminal: numbers of lines; "x.5" is a separator before x + 1. */
  private shown: number[] = []
  /** So many of them left at the front. */
  private shownBefore = 0
  /** Lines that the terminal has taken in, also those that left; it lags behind. Another run after everything was written again. */
  private parsed = 0
  private run = 0
  private lastShown = -Infinity
  private showUntil = -Infinity

  private unfinished: { timer?: number; text: string } = { text: '' }
  private infoTimer: number | undefined
  private readonly onInfo: (info: LoadedInfo) => void

  constructor(terminal: Terminal, stamped: boolean, onSearch: (state: SearchState) => void, onInfo: (info: LoadedInfo) => void) {
    super(terminal, onSearch)
    this.parser = new LineParser(stamped)
    this.onInfo = onInfo
    terminal.options.scrollback = KEEP * ROWS
  }

  // ---- the stream

  reset() {
    this.parser.reset()
    this.empty()
    this.edge = undefined
    this.dropped = this.atStart = false
    this.limit = KEEP
  }

  write(data: Uint8Array | string) {
    this.hideUnfinished()
    const added = this.parser.read(data)
    this.append(added)
    const rest = this.parser.unfinished
    if (rest) this.unfinished = { text: '', timer: window.setTimeout(() => this.showUnfinished(), UNFINISHED_MS) }
  }

  note(text: string) {
    this.write(`\x1b[90m[${text}]\x1b[0m\n`)
  }

  clear() {
    const last = this.lines.findLast((line) => !line.note)
    this.edge = last ? { stamp: last.stamp && `${last.stamp}~`, file: last.file, offset: last.offset + last.bytes, have: 0 } : this.edge
    this.atStart = false
    this.empty()
  }

  private empty() {
    this.lines = []
    this.cost = 0
    this.matchSeqs = []
    this.matchOrdinals = []
    this.forgetCurrent()
    this.render()
    this.tell()
    this.tellInfo()
  }

  private append(added: LogLine[]) {
    if (added.length === 0) return
    for (const line of added) {
      this.lines.push(line)
      this.cost += costOf(line)
      this.findIn(line, this.matchSeqs, this.matchOrdinals)
    }
    this.show(added)
    if (this.cost > this.limit + DROP_BLOCK) this.drop()
    this.tellInfo()
  }

  private drop() {
    let count = 0
    while (this.cost > this.limit && count < this.lines.length - 1) this.cost -= costOf(this.lines[count++])
    this.lines.splice(0, count)
    this.dropped = true
    this.atStart = false
    const first = this.lines[0].seq
    const gone = lowerBound(this.matchSeqs, first)
    this.matchSeqs.splice(0, gone)
    this.matchOrdinals.splice(0, gone)
    if (this.currentIndex >= 0) this.currentIndex = Math.max(-1, this.currentIndex - gone)
    const hidden = lowerBound(this.shown, first)
    this.shown.splice(0, hidden)
    this.shownBefore += hidden
  }

  // ---- a line without an end, e.g. "Waiting ..." of a program that goes on later

  private showUnfinished() {
    if (this.mode !== 'all') return
    this.unfinished = { text: toLine(0, this.parser.unfinished, false).raw }
    this.terminal.write(this.unfinished.text)
  }

  private hideUnfinished() {
    window.clearTimeout(this.unfinished.timer)
    if (this.unfinished.text) {
      // It is written again with the rest of its line: up over the rows it took, and everything below away.
      const rows = Math.ceil(widthOf(this.unfinished.text) / this.terminal.cols) - 1
      this.terminal.write(`\r${rows > 0 ? `\x1b[${rows}A` : ''}\x1b[J`)
    }
    this.unfinished = { text: '' }
  }

  // ---- older lines

  /** Before what the next older lines are wanted; undefined when there are none, or no room. */
  get cursor(): LogCursor | undefined {
    if (this.atStart || this.isFull) return undefined
    const first = this.first
    if (!first) return this.edge
    return { stamp: first.stamp, file: first.file, offset: first.offset, have: this.lines.length }
  }

  get isFull() {
    return this.cost >= KEEP_AT_MOST
  }

  /** The first line whose place in the log is known. After a reload the first ones may be the rest of a piece whose beginning is gone. */
  get first(): LogLine | undefined {
    return this.lines.find((line) => line.stamp !== undefined || line.file !== undefined)
  }

  /** Puts older lines in front; what is on the screen stays there. */
  prepend(part: LogPart, stamped: boolean) {
    this.atStart = part.atStart
    this.dropUnplaced()
    // The headline of a file stands above its first line.
    if (part.file !== null && this.lines[0]?.note && this.lines[0].text === `==> ${part.file} <==`) this.lines.shift()
    let seq = (this.lines[0]?.seq ?? 0) - part.lines.length
    let offset = part.offset
    const added = part.lines.map((content) => {
      const line = toLine(seq++, content, stamped)
      if (part.file !== null) {
        line.file = part.file
        line.offset = offset
        offset += line.bytes
      }
      return line
    })
    if (part.file !== null) added.unshift(toLine((added[0]?.seq ?? this.lines[0]?.seq ?? 1) - 1, `\x1b[90m==> ${part.file} <==\x1b[0m`, false))

    const seqs: number[] = []
    const ordinals: number[] = []
    for (const line of added) {
      this.cost += costOf(line)
      this.findIn(line, seqs, ordinals)
    }
    this.lines = added.concat(this.lines)
    this.matchSeqs = seqs.concat(this.matchSeqs).slice(-MAX_MATCHES)
    this.matchOrdinals = ordinals.concat(this.matchOrdinals).slice(-MAX_MATCHES)
    if (this.currentIndex >= 0) this.currentIndex += seqs.length
    this.limit = Math.min(KEEP_AT_MOST, Math.max(this.limit, this.cost + DROP_BLOCK * 5))
    this.terminal.options.scrollback = Math.round(this.limit * ROWS)
    this.render(true)
    this.tell()
    this.tellInfo()
  }

  /** Lines before the first one with a place: they come again with the older ones. */
  private dropUnplaced() {
    const first = this.first
    const count = first ? this.lines.indexOf(first) : 0
    const isHeadline = (line: LogLine) => line.note && line.text.startsWith('==> ')
    this.lines = this.lines.filter((line, index) => index >= count || isHeadline(line))
    this.search(false)
  }

  /** When the terminal has taken in everything that was written so far. */
  whenShown() {
    return new Promise<void>((resolve) => this.terminal.write('', resolve))
  }

  /** To the first line that is not older. False when that is before everything that is loaded. */
  goToTime(time: number): boolean {
    const stamp = new Date(time).toISOString().replace('Z', '000000Z')
    if (!this.first?.stamp || stamp < this.first.stamp) return false
    const line = this.lines.find((candidate) => candidate.stamp !== undefined && candidate.stamp >= stamp)
    const row = this.rowOf(line?.seq ?? this.lines.at(-1)!.seq)
    if (row !== undefined) this.terminal.scrollToLine(row)
    return true
  }

  // ---- what is shown

  setFilter(mode: FilterMode, context: number) {
    if (mode === this.mode && context === this.context) return
    const hadEffect = this.mode !== 'all' || mode !== 'all'
    this.mode = mode
    this.context = context
    if (hadEffect) this.render()
    this.tellInfo()
  }

  setTimes(withTimes: boolean) {
    if (withTimes === this.withTimes) return
    this.withTimes = withTimes
    this.render()
  }

  /** Writes everything again. Then the current match is shown, or with "stay" what was visible before. */
  private render(stay = false) {
    const buffer = this.terminal.buffer.active
    const isAtEnd = buffer.viewportY >= buffer.baseY
    const top = isAtEnd ? undefined : this.seqAt(buffer.viewportY)
    this.run++
    this.shown = []
    this.shownBefore = this.parsed = 0
    this.lastShown = this.showUntil = -Infinity
    this.unfinished.text = ''
    this.terminal.write('\x1bc') // in its turn, behind what is on its way already
    this.show(this.lines)
    this.version++
    const run = this.run
    this.terminal.write('', () => {
      if (run !== this.run) return
      this.version++
      // The marker of the current match went with the old rows.
      if (this.currentIndex >= 0) this.goTo(this.currentIndex)
      const row = top === undefined || (this.currentIndex >= 0 && !stay) ? undefined : this.rowOf(top)
      if (row !== undefined) this.terminal.scrollToLine(row)
      else if (stay && isAtEnd) this.terminal.scrollToBottom()
      this.draw(true)
    })
  }

  private show(lines: LogLine[]) {
    let text = ''
    let count = 0
    const run = this.run
    const flush = () => {
      if (!text) return
      const written = count
      this.terminal.write(text, () => {
        if (run === this.run) this.parsed += written
      })
      text = ''
      count = 0
    }
    const put = (line: LogLine) => {
      if (this.mode === 'only' && this.context > 0 && this.lastShown !== -Infinity && line.seq > this.lastShown + 1) {
        text += SEPARATOR
        this.shown.push(line.seq - 0.5)
        count++
      }
      text += this.withTimes && line.stamp ? `\x1b[90m${formatStamp(line.stamp)}\x1b[39m ${line.raw}` : line.raw
      // Colours may go on over several lines, but not past a gap.
      text += this.mode === 'all' ? '\r\n' : '\x1b[0m\r\n'
      this.shown.push(line.seq)
      this.lastShown = line.seq
      count++
      if (text.length > WRITE_CHUNK) flush()
    }

    if (this.mode === 'all' || !this.matcher) lines.forEach(put)
    else {
      const first = this.lines.length > 0 ? this.lines[0].seq : 0
      for (const line of lines) {
        const matches = !line.note && this.has(line)
        if (this.mode === 'hide') {
          if (!matches) put(line)
          continue
        }
        if (matches) {
          // The lines before it that are not there yet.
          for (let seq = Math.max(line.seq - this.context, this.lastShown + 1, first); seq < line.seq; seq++) {
            const before = this.lineOf(seq)
            if (before) put(before)
          }
          put(line)
          this.showUntil = line.seq + this.context
        } else if (line.seq <= this.showUntil) put(line)
      }
    }
    flush()
  }

  // ---- the search

  protected search(andShow = true) {
    this.matchSeqs = []
    this.matchOrdinals = []
    if (this.matcher) this.lines.forEach((line) => this.findIn(line, this.matchSeqs, this.matchOrdinals))
    if (andShow && this.mode !== 'all') this.render()
    this.tellInfo()
  }

  private findIn(line: LogLine, seqs: number[], ordinals: number[]) {
    if (!this.matcher || line.note || seqs.length >= MAX_MATCHES) return
    let ordinal = 0
    this.matcher(line.text, () => {
      seqs.push(line.seq)
      ordinals.push(ordinal++)
    })
  }

  private has(line: LogLine) {
    let found = false
    this.matcher!(line.text, () => (found = true))
    return found
  }

  protected get matchCount() {
    return this.matchSeqs.length
  }

  protected get isCapped() {
    return this.matchSeqs.length >= MAX_MATCHES
  }

  protected placeOf(index: number) {
    const row = this.rowOf(this.matchSeqs[index])
    return row === undefined ? undefined : { row, ordinal: this.matchOrdinals[index] }
  }

  protected prefixOf(text: string) {
    if (text.startsWith('==> ') && text.endsWith(' <==')) return -1
    return this.withTimes && /^\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} /.test(text) ? SHOWN_STAMP_LENGTH : 0
  }

  /** Lines are numbered without gaps, except where older ones were added or a headline taken away. */
  private lineOf(seq: number): LogLine | undefined {
    let [low, high] = [0, this.lines.length]
    while (low < high) {
      const middle = (low + high) >> 1
      if (this.lines[middle].seq < seq) low = middle + 1
      else high = middle
    }
    return this.lines[low]?.seq === seq ? this.lines[low] : undefined
  }

  /** The rows of the terminal are counted from the end: it throws old ones away by itself. */
  private rowOf(seq: number): number | undefined {
    const index = lowerBound(this.shown, seq)
    if (this.shown[index] !== seq || this.shownBefore + index >= this.parsed) return undefined
    const starts = this.rowStarts()
    const end = starts.length - (this.unfinished.text ? 1 : 0)
    return starts[end - (this.parsed - this.shownBefore - index)]
  }

  private seqAt(row: number): number | undefined {
    const starts = this.rowStarts()
    const end = starts.length - (this.unfinished.text ? 1 : 0)
    return this.shown[this.parsed - this.shownBefore - (end - lowerBound(starts, row))]
  }

  /** Soon, and with the number of matches: a busy log would have the page drawn all the time. */
  private tellInfo() {
    this.infoTimer ??= window.setTimeout(() => {
      this.infoTimer = undefined
      if (this.matcher) this.tell()
      this.onInfo({ lines: this.lines.length, shown: this.shown.length, since: findTime(this.lines), dropped: this.dropped, more: this.cursor !== undefined, full: this.isFull })
    }, 200)
  }

  dispose() {
    window.clearTimeout(this.infoTimer)
    window.clearTimeout(this.unfinished.timer)
    super.dispose()
  }
}

/** Index of the first that is not smaller. */
function lowerBound(sorted: number[], value: number): number {
  let [low, high] = [0, sorted.length]
  while (low < high) {
    const middle = (low + high) >> 1
    if (sorted[middle] < value) low = middle + 1
    else high = middle
  }
  return low
}

import type { IBufferLine, IDecoration, IMarker, Terminal } from '@xterm/xterm'
import { compile, noQuery, type Matcher, type SearchQuery } from './pattern'

/** What the search bar shows. */
export interface SearchState {
  error?: string
  total: number
  /** There are more, which are not counted. */
  capped: boolean
  /** Of the one that was jumped to: 1 is the first; 0: none. */
  current: number
}

export const noMatches: SearchState = { total: 0, capped: false, current: 0 }

/** No list of matches gets longer. */
export const MAX_MATCHES = 100_000
/** Decorations of one screen. */
const MAX_MARKED = 500

const colours = { match: '#5c4a1a', current: '#b8860b' }

/**
 * What is in a terminal pane, and the search in it. The search looks at everything that is loaded, also far above the visible part. Marked is only
 * what is visible, again and again as it changes, so that a hundred thousand matches cost no more than ten.
 */
export abstract class PaneView {
  protected readonly terminal: Terminal
  protected matcher: Matcher | undefined
  private query: SearchQuery = noQuery
  private error: string | undefined
  /** Index of the one that was jumped to, in the list of the view; -1: none. */
  protected currentIndex = -1
  private currentMarker: IMarker | undefined
  private currentOrdinal = 0
  private marks: { marker: IMarker; decoration?: IDecoration }[] = []
  private drawn = ''
  /** Grows with everything that changes what the terminal holds. */
  protected version = 0
  private frame: number | undefined
  private readonly subscriptions: { dispose(): void }[]
  private readonly onSearch: (state: SearchState) => void
  private rows: { version: number; cols: number; starts: number[] } | undefined

  constructor(terminal: Terminal, onSearch: (state: SearchState) => void) {
    this.terminal = terminal
    this.onSearch = onSearch
    this.subscriptions = [
      terminal.onWriteParsed(() => {
        this.version++
        this.onParsed()
        this.draw()
      }),
      terminal.onResize(() => {
        this.version++
        this.onParsed()
        this.draw()
      }),
      terminal.onRender(() => this.draw()), // also when the user scrolls
    ]
  }

  /** The stream begins again. */
  abstract reset(): void
  abstract write(data: Uint8Array | string): void
  /** A remark of the app, in a line of its own. */
  abstract note(text: string): void
  abstract clear(): void

  protected abstract get matchCount(): number
  protected abstract get isCapped(): boolean
  /** Where a match is: the row its line begins in, and which match of that line it is. Undefined when it is not shown (yet). */
  protected abstract placeOf(index: number): { row: number; ordinal: number } | undefined
  /** The query is another one. */
  protected abstract search(): void
  /** Something was written, or the rows are other ones. */
  protected onParsed() {}
  /** So many characters in front of a line belong to the app. */
  protected prefixOf(_text: string) {
    return 0
  }

  setQuery(query: SearchQuery) {
    if (JSON.stringify(query) === JSON.stringify(this.query)) return
    const { match, error } = compile(query)
    this.query = query
    this.matcher = match
    this.error = error
    this.forgetCurrent()
    this.search()
    this.tell()
    this.draw(true)
  }

  get hasMatches() {
    return this.matchCount > 0
  }

  /** To the match on the screen, or the last one before it: where somebody who begins to type is looking. */
  showNearest() {
    const { viewportY } = this.terminal.buffer.active
    let index = this.firstFrom(viewportY)
    const place = index < this.matchCount ? this.placeOf(index) : undefined
    if (!place || place.row >= viewportY + this.terminal.rows) index--
    if (index >= 0) this.goTo(index)
    else if (this.matchCount > 0) this.goTo(0)
  }

  /** The next or previous match. False when there is none in this direction, unless it goes round. */
  step(direction: 1 | -1, goRound = true): boolean {
    const count = this.matchCount
    if (count === 0) return false
    let index = this.currentIndex + direction
    if (this.currentIndex < 0) index = direction > 0 ? this.firstFrom(this.terminal.buffer.active.viewportY) : this.firstFrom(this.terminal.buffer.active.viewportY + this.terminal.rows) - 1
    if (index < 0 || index >= count) {
      if (!goRound) return false
      index = index < 0 ? count - 1 : 0
    }
    this.goTo(index)
    return true
  }

  jump(edge: 'first' | 'last') {
    if (this.matchCount > 0) this.goTo(edge === 'first' ? 0 : this.matchCount - 1)
  }

  /** No match is the current one any more: it is in another pane now. */
  leave() {
    this.forgetCurrent()
    this.tell()
    this.draw(true)
  }

  dispose() {
    if (this.frame !== undefined) cancelAnimationFrame(this.frame)
    this.subscriptions.forEach((subscription) => subscription.dispose())
  }

  protected goTo(index: number) {
    this.currentIndex = index
    this.currentMarker?.dispose()
    this.currentMarker = undefined
    const place = this.placeOf(index)
    if (place) {
      this.currentMarker = this.markerAt(place.row)
      this.currentOrdinal = place.ordinal
      this.scrollTo(place.row)
    }
    this.tell()
    this.draw(true)
  }

  /** Into the middle, unless it is visible. */
  protected scrollTo(row: number) {
    const { viewportY } = this.terminal.buffer.active
    if (row < viewportY || row >= viewportY + this.terminal.rows - 1) this.terminal.scrollToLine(Math.max(0, row - Math.floor(this.terminal.rows / 2)))
  }

  protected forgetCurrent() {
    this.currentIndex = -1
    this.currentMarker?.dispose()
    this.currentMarker = undefined
  }

  protected tell() {
    this.onSearch({ error: this.error, total: this.matchCount, capped: this.isCapped, current: this.currentIndex + 1 })
  }

  /** The rows in which the lines begin, first to last. A line that is not finished counts, the empty one behind the last line does not. */
  protected rowStarts(): number[] {
    const { cols } = this.terminal
    if (this.rows?.version === this.version && this.rows.cols === cols) return this.rows.starts
    const buffer = this.terminal.buffer.active
    const last = buffer.baseY + buffer.cursorY
    const starts: number[] = []
    for (let row = 0; row <= last; row++) if (!buffer.getLine(row)?.isWrapped) starts.push(row)
    if (buffer.cursorX === 0 && starts.at(-1) === last) starts.pop()
    this.rows = { version: this.version, cols, starts }
    return starts
  }

  /** Index of the first match that is in this row or below. */
  private firstFrom(row: number): number {
    let [low, high] = [0, this.matchCount]
    while (low < high) {
      const middle = (low + high) >> 1
      const place = this.placeOf(middle)
      if (!place || place.row < row) low = middle + 1
      else high = middle
    }
    return low
  }

  private markerAt(row: number) {
    const buffer = this.terminal.buffer.active
    return this.terminal.registerMarker(row - buffer.baseY - buffer.cursorY)
  }

  /** Marks what is visible, soon. */
  protected draw(always = false) {
    if (always) this.drawn = ''
    this.frame ??= requestAnimationFrame(() => {
      this.frame = undefined
      const { viewportY, length } = this.terminal.buffer.active
      const state = `${viewportY}/${length}/${this.version}/${this.terminal.cols}`
      if (state === this.drawn) return // drawn because of the marks themselves
      this.drawn = state
      this.mark()
    })
  }

  private mark() {
    const old = this.marks
    this.marks = []
    if (this.matcher) {
      const buffer = this.terminal.buffer.active
      const { rows, cols } = this.terminal
      const end = Math.min(buffer.viewportY + rows, buffer.length)
      let row = buffer.viewportY
      while (row > 0 && buffer.getLine(row)?.isWrapped) row--
      while (row < end) {
        const start = row
        const parts: IBufferLine[] = []
        do parts.push(buffer.getLine(row++)!)
        while (row < end && buffer.getLine(row)?.isWrapped)
        this.markLine(start, parts, cols, buffer.viewportY)
      }
    }
    old.forEach(({ marker, decoration }) => {
      decoration?.dispose()
      marker.dispose()
    })
  }

  private markLine(start: number, parts: IBufferLine[], cols: number, top: number) {
    // Characters and cells are not the same: a Chinese character is one of the former and two of the latter.
    let text = ''
    const cells: number[] = []
    parts.forEach((line, index) => {
      for (let x = 0; x < cols; x++) {
        const cell = line.getCell(x)
        if (!cell || cell.getWidth() === 0) continue
        const chars = cell.getChars() || ' '
        for (let i = 0; i < chars.length; i++) cells.push(index * cols + x)
        text += chars
      }
    })
    text = text.trimEnd()
    const prefix = this.prefixOf(text)
    if (prefix < 0) return
    let ordinal = 0
    this.matcher!(text.slice(prefix), (index, length) => {
      const isCurrent = this.currentMarker?.line === start && this.currentOrdinal === ordinal
      ordinal++
      const [from, to] = [cells[prefix + index], cells[prefix + index + length - 1] ?? cells[cells.length - 1]]
      for (let row = Math.floor(from / cols); row <= Math.floor(to / cols); row++) {
        if (start + row < top || this.marks.length >= MAX_MARKED) continue
        const x = row === Math.floor(from / cols) ? from % cols : 0
        const right = row === Math.floor(to / cols) ? to % cols : cols - 1
        const marker = this.markerAt(start + row)
        if (!marker) continue
        this.marks.push({ marker, decoration: this.terminal.registerDecoration({ marker, x, width: right - x + 1, backgroundColor: isCurrent ? colours.current : colours.match, foregroundColor: '#ffffff' }) })
      }
    })
  }
}

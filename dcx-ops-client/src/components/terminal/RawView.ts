import { MAX_MATCHES, PaneView } from './PaneView'

const SEARCH_AGAIN_MS = 1000

/**
 * The output of a job as it comes: progress lines that are written over and cursor movements work, because the terminal alone knows what is on
 * the screen. So the search reads it from there, and there is no filter.
 */
export class RawView extends PaneView {
  private matches: { row: number; ordinal: number }[] = []
  private timer: number | undefined

  reset() {
    this.terminal.reset()
    this.version++
    this.search()
    this.tell()
  }

  write(data: Uint8Array | string) {
    this.terminal.write(data)
  }

  note(text: string) {
    this.write(`\x1b[90m[${text}]\x1b[0m\r\n`)
  }

  clear() {
    this.terminal.clear()
    this.version++
    this.search()
    this.tell()
  }

  protected get matchCount() {
    return this.matches.length
  }

  protected get isCapped() {
    return this.matches.length >= MAX_MATCHES
  }

  protected placeOf(index: number) {
    return this.matches[index]
  }

  protected onParsed() {
    if (!this.matcher || this.timer !== undefined) return
    this.timer = window.setTimeout(() => {
      this.timer = undefined
      this.search()
      // New output comes at the end, so the place from the front stays.
      this.currentIndex = Math.min(this.currentIndex, this.matches.length - 1)
      this.tell()
    }, SEARCH_AGAIN_MS)
  }

  protected search() {
    this.matches = []
    if (!this.matcher) return
    const buffer = this.terminal.buffer.active
    const { cols } = this.terminal
    const starts = this.rowStarts()
    for (let i = 0; i < starts.length && this.matches.length < MAX_MATCHES; i++) {
      const end = starts[i + 1] ?? buffer.length
      let text = ''
      for (let row = starts[i]; row < end && (row === starts[i] || buffer.getLine(row)?.isWrapped); row++) text += buffer.getLine(row)!.translateToString(false, 0, cols)
      let ordinal = 0
      this.matcher(text.trimEnd(), () => this.matches.push({ row: starts[i], ordinal: ordinal++ }))
    }
  }

  dispose() {
    window.clearTimeout(this.timer)
    super.dispose()
  }
}

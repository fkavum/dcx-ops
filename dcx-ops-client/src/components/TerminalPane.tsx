import { ActionIcon, Badge, Button } from '@mantine/core'
import { useLocalStorage } from '@mantine/hooks'
import { FitAddon } from '@xterm/addon-fit'
import { Terminal } from '@xterm/xterm'
import { useEffect, useImperativeHandle, useRef, useState, type ReactNode, type Ref } from 'react'
import type { StreamMessage, StreamStatus } from '../api/types'
import { formatBytes } from './format'
import { StateBadge } from './StateBadge'
import { LogTools } from './terminal/LogTools'
import { LogView, type FilterMode, type LoadedInfo, type LogCursor, type LogPart } from './terminal/LogView'
import { noMatches, type PaneView, type SearchState } from './terminal/PaneView'
import { noQuery, type SearchQuery } from './terminal/pattern'
import { RawView } from './terminal/RawView'
import { SearchInput } from './terminal/SearchInput'

/** What a pane asks for when it opens; the whole output of a job can be downloaded from /api/jobs/{id}/output. */
const REPLAY_BYTES = 2 * 1024 * 1024
/** Output kept while paused. Older output is dropped: a paused pane may be forgotten. */
const PAUSE_BYTES = 8 * 1024 * 1024
const RECONNECT_MS = 2000
/** So long without output before an unfinished line counts as a question. */
const QUESTION_MS = 3000
/** After the last key, before everything is searched. */
const SEARCH_MS = 120
const OLDER_LINES = 5000
/** So far back somebody who wants one certain line is taken. */
const LOOK_BACK_LINES = 60_000

/**
 * What a pane can do when its stream is a log, a list of lines: show only some of them, and get older ones. The output of a job is not; it draws
 * on a screen, with lines that are written over.
 */
export interface LogFeatures {
  /** Each line begins with a time, as "docker logs -t" writes it. It is hidden unless wanted. */
  stamped: boolean
  loadOlder: (before: LogCursor, lines: number) => Promise<LogPart>
  onCreateAlert?: (query: SearchQuery) => void
  /** Search for this and go there, also in older lines. */
  openAt?: string
}

/** For a page that searches in several panes. */
export interface PaneHandle {
  /** False when there is no other match in this direction. */
  step: (direction: 1 | -1) => boolean
  jump: (edge: 'first' | 'last') => void
  /** The current match is in another pane. */
  leave: () => void
}

interface TerminalPaneProps {
  /** A job id or a tail id. */
  streamId: string
  /** Default: the title of the job or tail. */
  title?: ReactNode
  /** Default: fills its parent (use it inside <Page fill>, or in a flex/grid cell with a height). */
  height?: number | string
  /** Extra buttons in the bar, e.g. a close button. */
  actions?: ReactNode
  /** Called once with the final state. */
  onEnd?: (status: StreamStatus) => void
  /** Below the output, also when the pane fills the window. */
  footer?: ReactNode
  /** The last line, when nothing came after it for a while and it ends like a question. A guess; null as soon as there is output again. */
  onQuestion?: (line: string | null) => void
  log?: LogFeatures
  /** A search that this pane takes over whenever it changes. */
  sharedQuery?: SearchQuery
  onSearch?: (state: SearchState) => void
  handle?: Ref<PaneHandle>
}

/** Read-only terminal that follows a job or a tail: replays what is there, then goes on live. */
export function TerminalPane({ streamId, title, height, actions, onEnd, footer, onQuestion, log, sharedQuery, onSearch, handle }: TerminalPaneProps) {
  const screen = useRef<HTMLDivElement>(null)
  const view = useRef<{ content: PaneView; setPaused: (paused: boolean) => void }>(null)
  const onEndRef = useRef(onEnd)
  const onQuestionRef = useRef(onQuestion)
  const onSearchRef = useRef(onSearch)
  const logRef = useRef(log)
  const [status, setStatus] = useState<StreamStatus>()
  const [connection, setConnection] = useState<'open' | 'lost' | 'gone'>('open')
  const [paused, setPaused] = useState(false)
  const [query, setQuery] = useState(sharedQuery ?? noQuery)
  const [taken, setTaken] = useState(sharedQuery)
  /** Typed here, so the pane goes to a match; a search in several panes only counts at first. */
  const [isOwn, setIsOwn] = useState(true)
  const [found, setFound] = useState(noMatches)
  const [filter, setFilter] = useState<{ mode: FilterMode; context: number }>({ mode: 'all', context: 3 })
  const [info, setInfo] = useState<LoadedInfo>()
  const [withTimes, setWithTimes] = useLocalStorage({ key: 'dcx-ops.logs.times', defaultValue: false, getInitialValueInEffect: false })
  const [loading, setLoading] = useState(false)
  const [message, setMessage] = useState<{ text: string; isGood?: boolean }>()
  const [isWholeScreen, setIsWholeScreen] = useState(false)
  const pane = useRef<HTMLElement>(null)
  /** Fills the window. The terminal itself follows its size by the ResizeObserver below. */
  const [maximized, setMaximized] = useState(false)

  if (sharedQuery && sharedQuery !== taken) {
    setTaken(sharedQuery)
    setQuery(sharedQuery)
    setIsOwn(false)
  }

  useEffect(() => {
    onEndRef.current = onEnd
    onQuestionRef.current = onQuestion
    onSearchRef.current = onSearch
    logRef.current = log
  })

  useEffect(() => {
    const terminal = new Terminal({
      convertEol: true, // output comes from pipes, not from a tty: lines end with \n only
      disableStdin: true,
      cursorInactiveStyle: 'none',
      scrollback: 50_000,
      fontSize: 12,
      fontFamily: 'ui-monospace, SFMono-Regular, Menlo, Consolas, "Liberation Mono", monospace',
      theme: { background: '#16181d', foreground: '#d5d9e0', cursor: '#16181d', selectionBackground: '#3d5a80', brightBlack: '#868e9c' },
      allowProposedApi: true, // search decorations
    })
    const fit = new FitAddon()
    terminal.loadAddon(fit)
    terminal.open(screen.current!)
    const tell = (state: SearchState) => {
      setFound(state)
      onSearchRef.current?.(state)
    }
    const content = logRef.current ? new LogView(terminal, logRef.current.stamped, tell, setInfo) : new RawView(terminal, tell)
    const resize = new ResizeObserver(([entry]) => {
      // Hidden panes have no size, and fitting to nothing would wrap everything to one column.
      if (entry.contentRect.width > 0 && entry.contentRect.height > 0) fit.fit()
    })
    resize.observe(screen.current!)

    let held: (Uint8Array | string)[] | null = null
    let heldBytes = 0
    let quiet: number | undefined
    const listen = () => {
      onQuestionRef.current?.(null)
      window.clearTimeout(quiet)
      quiet = window.setTimeout(() => !held && onQuestionRef.current?.(findQuestion(terminal)), QUESTION_MS)
    }
    const write = (data: Uint8Array | string) => {
      listen()
      if (!held) {
        content.write(data)
        return
      }
      held.push(data)
      heldBytes += data.length
      while (heldBytes > PAUSE_BYTES) heldBytes -= held.shift()!.length
    }
    const note = (text: string) => write(`\x1b[90m[${text}]\x1b[0m\r\n`)

    let socket: WebSocket
    let timer: number | undefined
    let closed = false
    let finished = false

    function connect() {
      const scheme = location.protocol === 'https:' ? 'wss' : 'ws'
      const current = new WebSocket(
        `${scheme}://${location.host}/api/streams/${encodeURIComponent(streamId)}?tailBytes=${REPLAY_BYTES}`,
      )
      socket = current
      current.binaryType = 'arraybuffer'
      current.onmessage = ({ data }: MessageEvent<ArrayBuffer | string>) => {
        if (closed) return
        if (typeof data !== 'string') {
          write(new Uint8Array(data))
          return
        }
        const message = JSON.parse(data) as StreamMessage
        switch (message.type) {
          case 'info':
            // Every connection replays from the start.
            content.reset()
            if (held) held = []
            heldBytes = 0
            setStatus(message)
            setConnection('open')
            break
          case 'skipped':
            note(`${formatBytes(message.bytes)} of earlier output not shown`)
            break
          case 'end':
            finished = true
            window.clearTimeout(quiet)
            onQuestionRef.current?.(null)
            setStatus(message)
            if (message.error) write(`\x1b[31m${message.error}\x1b[0m\r\n`)
            onEndRef.current?.(message)
            break
          case 'notFound':
            finished = true
            setConnection('gone')
            break
        }
      }
      current.onclose = () => {
        if (closed || finished) return
        setConnection('lost')
        timer = window.setTimeout(connect, RECONNECT_MS)
      }
    }
    connect()

    view.current = {
      content,
      setPaused(pause) {
        if (pause) {
          held ??= []
          return
        }
        const waiting = held ?? []
        held = null
        heldBytes = 0
        waiting.forEach((data) => content.write(data))
        listen()
      },
    }

    return () => {
      closed = true
      window.clearTimeout(timer)
      window.clearTimeout(quiet)
      onQuestionRef.current?.(null)
      socket.close()
      resize.disconnect()
      content.dispose()
      terminal.dispose()
      view.current = null
      setInfo(undefined)
      setMessage(undefined)
      setStatus(undefined)
      setConnection('open')
      setPaused(false)
    }
  }, [streamId])

  useEffect(() => {
    if (!maximized) return
    // Capturing: the terminal, or a dialog the pane is in, would otherwise take the key.
    const leave = (event: KeyboardEvent) => {
      // Out of the whole screen first; the browser does that by itself.
      if (event.key !== 'Escape' || document.fullscreenElement) return
      // Meant for a dialog that was opened from the pane.
      if ([...document.querySelectorAll('[role=dialog]')].some((dialog) => !dialog.contains(pane.current))) return
      event.stopPropagation()
      event.preventDefault()
      setMaximized(false)
    }
    window.addEventListener('keydown', leave, true)
    return () => window.removeEventListener('keydown', leave, true)
  }, [maximized])

  function toggleMaximized() {
    if (document.fullscreenElement) void document.exitFullscreen()
    setMaximized(!maximized)
  }

  /** The second step, without the browser around it. Its Esc only leads back to the first. */
  function toggleBrowserFullscreen() {
    if (document.fullscreenElement) void document.exitFullscreen()
    else pane.current?.requestFullscreen().catch(() => {}) // the browser may refuse; the pane then still fills the window
  }

  useEffect(() => {
    const leave = () => setIsWholeScreen(document.fullscreenElement !== null)
    document.addEventListener('fullscreenchange', leave)
    return () => document.removeEventListener('fullscreenchange', leave)
  }, [])

  // Also when another stream has come into the pane.
  useEffect(() => {
    const timer = window.setTimeout(
      () => {
        const content = view.current?.content
        content?.setQuery(query)
        if (isOwn && query.text) content?.showNearest()
      },
      query.text ? SEARCH_MS : 0,
    )
    return () => window.clearTimeout(timer)
  }, [query, isOwn, streamId])

  const { mode, context } = filter
  // Without a search every line would match, or none.
  const activeMode = query.text && !found.error ? mode : 'all'
  useEffect(() => logView()?.setFilter(activeMode, context), [activeMode, context, streamId])
  useEffect(() => logView()?.setTimes(withTimes), [withTimes, streamId])

  useImperativeHandle(handle, () => ({
    step: (direction) => view.current?.content.step(direction, false) ?? false,
    jump: (edge) => view.current?.content.jump(edge),
    leave: () => view.current?.content.leave(),
  }))

  function logView() {
    const content = view.current?.content
    return content instanceof LogView ? content : undefined
  }

  function search(next: SearchQuery) {
    setQuery(next)
    setIsOwn(true)
    setMessage(undefined)
  }

  /** False when nothing came. */
  async function loadOlder(lines = OLDER_LINES): Promise<boolean> {
    const content = logView()
    const before = content?.cursor
    if (!content || !before) return false
    setLoading(true)
    setMessage(undefined)
    try {
      const part = await logRef.current!.loadOlder(before, lines)
      if (content !== logView()) return false
      content.prepend(part, logRef.current!.stamped)
      if (part.atStart) setMessage({ text: 'This is where the log begins', isGood: true })
      else if (content.isFull) setMessage({ text: 'The pane is full; no more older lines fit' })
      await content.whenShown()
      return part.lines.length > 0
    } catch (e) {
      setMessage({ text: (e as Error).message })
      return false
    } finally {
      setLoading(false)
    }
  }

  async function goToTime(clock: string) {
    const time = new Date(`${new Date().toDateString()} ${clock}`)
    if (time.getTime() > Date.now()) time.setDate(time.getDate() - 1)
    for (let back = 0; !logView()?.goToTime(time.getTime()); back += OLDER_LINES * 2) {
      if (back >= LOOK_BACK_LINES || !(await loadOlder(OLDER_LINES * 2))) {
        setMessage({ text: `Nothing from ${clock} was found; this is the oldest that is loaded` })
        return
      }
    }
  }

  /** Once, when the log is there. */
  const openAt = log?.openAt
  const isLoaded = info !== undefined
  useEffect(() => {
    if (!openAt || !isLoaded) return
    let left = false
    const go = async () => {
      setQuery({ ...noQuery, text: openAt, matchCase: true })
      setIsOwn(true)
      const content = logView()
      for (let back = 0; !left && content && back < LOOK_BACK_LINES; back += OLDER_LINES) {
        await new Promise((resolve) => window.setTimeout(resolve, SEARCH_MS * 3)) // what is there already comes in, and is searched
        if (content.hasMatches) return content.showNearest()
        if (!(await loadOlder())) break
      }
      if (!left && content && !content.hasMatches) setMessage({ text: 'This line is not in the log any more, or further back' })
    }
    void go()
    return () => {
      left = true
    }
    // oxlint-disable-next-line react-hooks/exhaustive-deps
  }, [openAt, isLoaded])

  function togglePause() {
    view.current?.setPaused(!paused)
    setPaused(!paused)
  }

  const searchInput = (
    <SearchInput query={query} onChange={search} state={found} hidden={activeMode === 'hide'} onStep={(direction) => view.current?.content.step(direction)} withinPortal={!isWholeScreen} />
  )
  const size = height === undefined ? { flex: 1, height: '100%' } : { height }
  return (
    <>
      {/* Holds the place, so that the panes next to it keep theirs. */}
      {maximized && <div style={size} />}
      <section ref={pane} className={maximized ? 'terminal-pane maximized' : 'terminal-pane'} style={maximized ? undefined : size}>
        <div className="terminal-bar">
          {connection === 'lost' && <Badge color="orange" tt="none">reconnecting…</Badge>}
          {connection === 'gone' && <Badge color="gray" tt="none">stream is gone</Badge>}
          {connection === 'open' && status && <StateBadge state={status.state} exitCode={status.exitCode} />}
          <span className="terminal-title" title={status?.commandLine} onDoubleClick={toggleMaximized}>
            {title ?? status?.title}
          </span>
          {!log && searchInput}
          <Button variant={paused ? 'filled' : 'subtle'} color={paused ? 'yellow' : 'gray'} size="compact-xs" onClick={togglePause}>
            {paused ? 'Resume' : 'Pause'}
          </Button>
          <Button variant="subtle" color="gray" size="compact-xs" onClick={() => view.current?.content.clear()}>
            Clear
          </Button>
          {maximized && document.fullscreenEnabled && (
            <Button variant="subtle" color="gray" size="compact-xs" title="Without the browser around it" onClick={toggleBrowserFullscreen}>
              Whole screen
            </Button>
          )}
          <ActionIcon
            aria-label={maximized ? 'Leave full window' : 'Fill the window'}
            title={maximized ? 'Back to the page (Esc)' : 'Fill the window (or double-click the title)'}
            aria-pressed={maximized}
            onClick={toggleMaximized}
          >
            <MaximizeIcon active={maximized} />
          </ActionIcon>
          {actions}
        </div>
        {log && (
          <div className="terminal-tools">
            {searchInput}
            <LogTools
              query={query}
              onQuery={search}
              mode={mode}
              context={context}
              onFilter={(nextMode, nextContext) => setFilter({ mode: nextMode, context: nextContext })}
              info={info}
              times={log.stamped ? { shown: withTimes, onChange: setWithTimes, onGoTo: (time) => void goToTime(time) } : undefined}
              onOlder={info?.more ? () => void loadOlder() : undefined}
              loading={loading}
              message={message}
              onCreateAlert={
                log.onCreateAlert &&
                (() => {
                  if (document.fullscreenElement) void document.exitFullscreen()
                  log.onCreateAlert!(query)
                })
              }
              withinPortal={!isWholeScreen}
            />
          </div>
        )}
        <div className="terminal-screen" ref={screen} />
        {footer && <div className="terminal-footer">{footer}</div>}
      </section>
    </>
  )
}

/** The line the cursor is in, when it ends the way questions do: "Password: ", "Go on? [y/N]". */
function findQuestion(terminal: Terminal): string | null {
  const buffer = terminal.buffer.active
  if (buffer.cursorX === 0) return null
  let index = buffer.baseY + buffer.cursorY
  let text = buffer.getLine(index)?.translateToString(true) ?? ''
  while (index > 0 && buffer.getLine(index)?.isWrapped) text = (buffer.getLine(--index)?.translateToString() ?? '') + text
  return /[:?>\])]\s*$/.test(text) ? text.trim() : null
}

function MaximizeIcon({ active }: { active: boolean }) {
  return (
    <svg width="14" height="14" viewBox="0 0 14 14" fill="none" stroke="currentColor" strokeWidth="1.5" aria-hidden>
      <path d={active ? 'M5.5 1v4.5H1M8.5 1v4.5H13M5.5 13V8.5H1M8.5 13V8.5H13' : 'M1 5V1h4M9 1h4v4M1 9v4h4M13 9v4H9'} />
    </svg>
  )
}

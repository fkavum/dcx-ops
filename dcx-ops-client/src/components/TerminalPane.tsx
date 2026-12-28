import { ActionIcon, Badge, Button, TextInput } from '@mantine/core'
import { FitAddon } from '@xterm/addon-fit'
import { SearchAddon } from '@xterm/addon-search'
import { Terminal } from '@xterm/xterm'
import { useEffect, useRef, useState, type ReactNode } from 'react'
import type { StreamMessage, StreamStatus } from '../api/types'
import { formatBytes } from './format'
import { StateBadge } from './StateBadge'

/** What a pane asks for when it opens; the whole output of a job can be downloaded from /api/jobs/{id}/output. */
const REPLAY_BYTES = 2 * 1024 * 1024
/** Output kept while paused. Older output is dropped: a paused pane may be forgotten. */
const PAUSE_BYTES = 8 * 1024 * 1024
const RECONNECT_MS = 2000
/** So long without output before an unfinished line counts as a question. */
const QUESTION_MS = 3000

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
}

/** Read-only terminal that follows a job or a tail: replays what is there, then goes on live. */
export function TerminalPane({ streamId, title, height, actions, onEnd, footer, onQuestion }: TerminalPaneProps) {
  const screen = useRef<HTMLDivElement>(null)
  const view = useRef<{ terminal: Terminal; search: SearchAddon; setPaused: (paused: boolean) => void }>(null)
  const onEndRef = useRef(onEnd)
  const onQuestionRef = useRef(onQuestion)
  const [status, setStatus] = useState<StreamStatus>()
  const [connection, setConnection] = useState<'open' | 'lost' | 'gone'>('open')
  const [paused, setPaused] = useState(false)
  const [query, setQuery] = useState('')
  const pane = useRef<HTMLElement>(null)
  /** Fills the window. The terminal itself follows its size by the ResizeObserver below. */
  const [maximized, setMaximized] = useState(false)

  useEffect(() => {
    onEndRef.current = onEnd
    onQuestionRef.current = onQuestion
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
    const search = new SearchAddon()
    terminal.loadAddon(fit)
    terminal.loadAddon(search)
    terminal.open(screen.current!)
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
        terminal.write(data)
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
            terminal.reset()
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
      terminal,
      search,
      setPaused(pause) {
        if (pause) {
          held ??= []
          return
        }
        const waiting = held ?? []
        held = null
        heldBytes = 0
        waiting.forEach((data) => terminal.write(data))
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
      terminal.dispose()
      view.current = null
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

  function find(direction: 'next' | 'previous', text = query, incremental = false) {
    const search = view.current?.search
    if (!text) {
      search?.clearDecorations()
      return
    }
    const decorations = {
      matchBackground: '#5c4a1a',
      matchOverviewRuler: '#d9a520',
      activeMatchBackground: '#b8860b',
      activeMatchColorOverviewRuler: '#ffffff',
    }
    if (direction === 'next') search?.findNext(text, { incremental, decorations })
    else search?.findPrevious(text, { incremental, decorations })
  }

  function togglePause() {
    view.current?.setPaused(!paused)
    setPaused(!paused)
  }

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
          <TextInput
            className="terminal-find"
            placeholder="Find"
            aria-label="Find in output"
            value={query}
            onChange={(event) => {
              setQuery(event.currentTarget.value)
              find('next', event.currentTarget.value, true)
            }}
            onKeyDown={(event) => {
              if (event.key === 'Enter') find(event.shiftKey ? 'previous' : 'next')
            }}
          />
          <ActionIcon className="terminal-find-step" aria-label="Previous match" onClick={() => find('previous')} disabled={!query}>
            ↑
          </ActionIcon>
          <ActionIcon className="terminal-find-step" aria-label="Next match" onClick={() => find('next')} disabled={!query}>
            ↓
          </ActionIcon>
          <Button variant={paused ? 'filled' : 'subtle'} color={paused ? 'yellow' : 'gray'} size="compact-xs" onClick={togglePause}>
            {paused ? 'Resume' : 'Pause'}
          </Button>
          <Button variant="subtle" color="gray" size="compact-xs" onClick={() => view.current?.terminal.clear()}>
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

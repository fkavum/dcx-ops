import { Button, Menu, Select, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import type { FilterMode, LoadedInfo } from './LogView'
import type { SearchQuery } from './pattern'

/** The search bar in one click. Rough on purpose: a pattern of one's own can begin with one of these. */
const levels = [
  { label: 'Errors', title: 'Search for errors', text: '\\b(error|err|fatal|critical|crit|panic|exception|fail(ed|ure)?)\\b|exception' },
  { label: 'Warnings', title: 'Search for warnings', text: '\\bwarn(ing)?s?\\b' },
]

interface LogToolsProps {
  query: SearchQuery
  onQuery: (query: SearchQuery) => void
  mode: FilterMode
  context: number
  onFilter: (mode: FilterMode, context: number) => void
  info: LoadedInfo | undefined
  /** Undefined: these lines have no times of docker. */
  times?: { shown: boolean; onChange: (shown: boolean) => void; onGoTo: (time: string) => void }
  /** Undefined: nothing older is there, or there is no room. */
  onOlder?: () => void
  loading: boolean
  /** What came of the last request, e.g. that this is the beginning. */
  message?: { text: string; isGood?: boolean }
  onCreateAlert?: () => void
  /** False while the pane is the whole screen: only what is inside it can be seen then. */
  withinPortal: boolean
}

/** The second line of a log pane: what is shown of the log, and how much of it is there. */
export function LogTools({ query, onQuery, mode, context, onFilter, info, times, onOlder, loading, message, onCreateAlert, withinPortal }: LogToolsProps) {
  const [time, setTime] = useState('')
  return (
    <>
      <Select
        aria-label="Lines to show"
        className="terminal-filter"
        allowDeselect={false}
        comboboxProps={{ withinPortal, width: 190 }}
        data={[
          { value: 'all', label: 'All lines' },
          { value: 'only', label: 'Only matching lines' },
          { value: 'hide', label: 'Hide matching lines' },
        ]}
        value={mode}
        onChange={(value) => value && onFilter(value as FilterMode, context)}
      />
      {mode === 'only' && (
        <Select
          aria-label="Lines around each match"
          title="Lines around each match"
          className="terminal-context"
          allowDeselect={false}
          comboboxProps={{ withinPortal }}
          data={['0', '1', '3', '10', '30'].map((value) => ({ value, label: `± ${value}` }))}
          value={String(context)}
          onChange={(value) => value && onFilter(mode, Number(value))}
        />
      )}
      {levels.map(({ label, title, text }) => {
        const active = query.regex && query.text === text
        return (
          <Button key={label} size="compact-xs" variant={active ? 'filled' : 'default'} aria-pressed={active} title={title} onClick={() => onQuery(active ? { ...query, text: '' } : { text, regex: true, matchCase: false, wholeWord: false })}>
            {label}
          </Button>
        )
      })}
      {onCreateAlert && query.text && (
        <Button size="compact-xs" variant="default" title="Create an alert from this search: a message when such a line comes" onClick={onCreateAlert}>
          Alert…
        </Button>
      )}
      <Text className="terminal-loaded" fz={11} c={message && !message.isGood ? 'orange' : 'dimmed'} truncate title={info?.dropped ? 'The pane keeps about 50,000 lines; older ones were dropped' : undefined}>
        {message?.text ?? (info && `${mode !== 'all' && query.text ? `${info.shown.toLocaleString()} of ` : ''}${info.lines.toLocaleString()} lines${info.since ? ` since ${info.since}` : ''}`)}
      </Text>
      <Button size="compact-xs" variant="default" loading={loading} disabled={!onOlder} title="Load earlier lines of this log" onClick={onOlder}>
        Load older
      </Button>
      {times && (
        <Menu withinPortal={withinPortal} position="bottom-end">
          <Menu.Target>
            <Button size="compact-xs" variant={times.shown ? 'light' : 'default'}>
              Times
            </Button>
          </Menu.Target>
          <Menu.Dropdown>
            <Menu.Item fz="sm" onClick={() => times.onChange(!times.shown)}>
              {times.shown ? 'Hide the time of each line' : 'Show the time of each line'}
            </Menu.Item>
            <form
              className="terminal-goto"
              onSubmit={(event) => {
                event.preventDefault()
                if (time) times.onGoTo(time)
              }}
            >
              <TextInput type="time" step={1} label="Go to" aria-label="Go to time" value={time} onChange={(event) => setTime(event.currentTarget.value)} />
              <Button type="submit" variant="default" disabled={!time}>
                Go
              </Button>
            </form>
          </Menu.Dropdown>
        </Menu>
      )}
    </>
  )
}

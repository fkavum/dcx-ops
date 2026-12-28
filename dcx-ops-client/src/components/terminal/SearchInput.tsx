import { ActionIcon, TextInput, Tooltip, UnstyledButton } from '@mantine/core'
import type { SearchState } from './PaneView'
import type { SearchQuery } from './pattern'

interface SearchInputProps {
  query: SearchQuery
  onChange: (query: SearchQuery) => void
  state: SearchState
  onStep: (direction: 1 | -1) => void
  /** They are filtered out, so nothing can be jumped to. */
  hidden?: boolean
  label?: string
  placeholder?: string
  withinPortal?: boolean
}

const switches = [
  { key: 'matchCase', sign: 'Aa', label: 'Match case' },
  { key: 'wholeWord', sign: '“ab”', label: 'Whole words' },
  { key: 'regex', sign: '.*', label: 'Regular expression' },
] as const

/** What to search for, how, how much there is, and to the next one. Enter goes to the next, Shift+Enter to the previous. */
export function SearchInput({ query, onChange, state, onStep, hidden = false, label = 'Find in output', placeholder = 'Find', withinPortal = true }: SearchInputProps) {
  const total = `${state.total.toLocaleString()}${state.capped ? '+' : ''}`
  const count = !query.text ? '' : state.error ? 'not valid' : hidden ? `${total} hidden` : state.current > 0 ? `${state.current.toLocaleString()} of ${total}` : total
  return (
    <div className="terminal-search">
      <Tooltip label={state.error} disabled={!state.error} position="bottom-start" withinPortal={withinPortal} multiline maw={320}>
        <TextInput
          className="terminal-find"
          placeholder={placeholder}
          aria-label={label}
          value={query.text}
          error={!!state.error}
          spellCheck={false}
          autoComplete="off"
          rightSectionWidth={72}
          rightSection={
            <div className="terminal-switches">
              {switches.map(({ key, sign, label: name }) => (
                <UnstyledButton key={key} aria-label={name} title={name} aria-pressed={query[key]} onMouseDown={(event) => event.preventDefault()} onClick={() => onChange({ ...query, [key]: !query[key] })}>
                  {sign}
                </UnstyledButton>
              ))}
            </div>
          }
          onChange={(event) => onChange({ ...query, text: event.currentTarget.value })}
          onKeyDown={(event) => {
            if (event.key === 'Enter') {
              event.preventDefault()
              onStep(event.shiftKey ? -1 : 1)
            }
          }}
        />
      </Tooltip>
      <span className="terminal-count" role="status" aria-label="Matches">
        {count}
      </span>
      <ActionIcon size="sm" aria-label="Previous match" title="Previous (Shift+Enter)" onClick={() => onStep(-1)} disabled={hidden || state.total === 0}>
        ↑
      </ActionIcon>
      <ActionIcon size="sm" aria-label="Next match" title="Next (Enter)" onClick={() => onStep(1)} disabled={hidden || state.total === 0}>
        ↓
      </ActionIcon>
    </div>
  )
}

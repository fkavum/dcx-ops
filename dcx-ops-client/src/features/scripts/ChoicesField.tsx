import { ActionIcon, Button, Group, Input, TextInput } from '@mantine/core'
import { useRef, type ClipboardEvent } from 'react'
import { SortableList } from '../../components/SortableList'
import { newKey, type ChoiceDraft } from './draft'

interface ChoicesFieldProps {
  /** Unique on the page. */
  id: string
  choices: ChoiceDraft[]
  onChange: (choices: ChoiceDraft[]) => void
  error?: string
  /** Of one choice. */
  errorOf: (index: number) => string | undefined
}

/** The entries of a dropdown: what is passed, and what is shown when that says more. */
export function ChoicesField({ id, choices, onChange, error, errorOf }: ChoicesFieldProps) {
  const list = useRef<HTMLDivElement>(null)
  const change = (key: string, part: Partial<ChoiceDraft>) => onChange(choices.map((choice) => (choice.key === key ? { ...choice, ...part } : choice)))

  function add() {
    onChange([...choices, { key: newKey(), value: '', label: '' }])
    // The new line is there after this render.
    requestAnimationFrame(() => [...(list.current?.querySelectorAll<HTMLInputElement>('[data-choice-value]') ?? [])].at(-1)?.focus())
  }

  /** A pasted list becomes an entry for each line. */
  function paste(index: number, event: ClipboardEvent) {
    const lines = event.clipboardData.getData('text').split('\n').map((line) => line.trim()).filter(Boolean)
    if (lines.length < 2) return
    event.preventDefault()
    const added = lines.map((value) => ({ key: newKey(), value, label: '' }))
    onChange([...choices.slice(0, index + (choices[index].value ? 1 : 0)), ...added, ...choices.slice(index + 1)])
  }

  return (
    <Input.Wrapper label="Choices" description="What is passed, and what the dropdown shows when that is clearer. Paste a list to add a line for each." error={choices.length === 0 ? error : undefined} size="xs">
      <div ref={list}>
        <SortableList
          scope={id}
          items={choices}
          keyOf={({ key }) => key}
          nameOf={({ value }) => value || 'the empty choice'}
          onMove={(key, index) => {
            const rest = choices.filter((choice) => choice.key !== key)
            onChange(rest.toSpliced(index, 0, choices.find((choice) => choice.key === key)!))
          }}
        >
          {(choice, handle) => {
            const index = choices.indexOf(choice)
            return (
              <Group gap={4} wrap="nowrap" align="flex-start" py={2}>
                {handle}
                <TextInput
                  flex={1}
                  aria-label="Value"
                  placeholder="value"
                  data-choice-value
                  value={choice.value}
                  error={errorOf(index)}
                  onChange={(event) => change(choice.key, { value: event.currentTarget.value })}
                  onPaste={(event) => paste(index, event)}
                  onKeyDown={(event) => event.key === 'Enter' && add()}
                  autoComplete="off"
                  spellCheck={false}
                />
                <TextInput
                  flex={1}
                  aria-label={`Shown for ${choice.value}`}
                  placeholder={choice.value ? `shown as ${choice.value}` : 'shown as'}
                  value={choice.label}
                  onChange={(event) => change(choice.key, { label: event.currentTarget.value })}
                  onKeyDown={(event) => event.key === 'Enter' && add()}
                  autoComplete="off"
                />
                <ActionIcon aria-label={`Remove ${choice.value || 'this choice'}`} onClick={() => onChange(choices.filter(({ key }) => key !== choice.key))}>
                  ✕
                </ActionIcon>
              </Group>
            )
          }}
        </SortableList>
      </div>
      <Button size="compact-xs" variant="default" mt={4} onClick={add}>
        Add a choice
      </Button>
    </Input.Wrapper>
  )
}

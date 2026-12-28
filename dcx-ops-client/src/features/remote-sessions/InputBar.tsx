import { Button, Checkbox, Group, Text, TextInput } from '@mantine/core'
import { useRef, useState } from 'react'
import { SecretInput } from '../../components/SecretInput'
import { sendInput, type SessionInput } from './api'

interface InputBarProps {
  host: string
  session: string
  /** The last line of the output, when it looks like a question. */
  question: string | null
}

const asksForSecret = (question: string) => /pass(word|phrase|code)|\bpin\b|secret|token/i.test(question)

const keys: { key: NonNullable<SessionInput['key']>; label: string; title: string }[] = [
  { key: 'enter', label: 'Enter', title: 'Only the Enter key' },
  { key: 'ctrlC', label: 'Ctrl-C', title: 'Interrupts the program; most end' },
  { key: 'ctrlD', label: 'Ctrl-D', title: 'End of input' },
]

/** Types into the terminal of a run that is alive. */
export function InputBar({ host, session, question }: InputBarProps) {
  const input = useRef<HTMLInputElement>(null)
  const [text, setText] = useState('')
  const [hidden, setHidden] = useState(false)
  const [enter, setEnter] = useState(true)
  const [sending, setSending] = useState(false)
  const [error, setError] = useState<string>()

  // Only while the box is empty: nothing that is being typed changes under the hand.
  const suggested = question !== null && asksForSecret(question)
  const [seen, setSeen] = useState(question)
  if (seen !== question) {
    setSeen(question)
    if (question !== null && !text) setHidden(suggested)
  }

  async function send(what: SessionInput) {
    setSending(true)
    setError(undefined)
    try {
      await sendInput(host, session, what)
      if (what.text !== undefined) setText('')
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setSending(false)
    }
  }

  const sendText = () => (text || enter) && !sending && void send({ text, enter, hidden })
  const field = {
    ref: input,
    'aria-label': 'Send input',
    placeholder: hidden ? 'Send input, not shown' : 'Send input',
    value: text,
    readOnly: sending, // not disabled: that would lose the focus
    onChange: (event: React.ChangeEvent<HTMLInputElement>) => setText(event.currentTarget.value),
    onKeyDown: (event: React.KeyboardEvent<HTMLInputElement>) => event.key === 'Enter' && !event.nativeEvent.isComposing && sendText(),
    style: { flex: '1 1 180px' },
  }

  return (
    <div className="input-bar">
      <Group gap="xs">
        {hidden ? <SecretInput {...field} /> : <TextInput {...field} autoComplete="off" spellCheck={false} />}
        <Button onClick={sendText} loading={sending} disabled={!text && !enter}>
          Send
        </Button>
        <Checkbox label="Hidden" title="For passwords: not shown here, and only sent while the terminal does not show it either" checked={hidden} onChange={(event) => setHidden(event.currentTarget.checked)} />
        <Checkbox label="then Enter" title="Press Enter after the text" checked={enter} onChange={(event) => setEnter(event.currentTarget.checked)} />
        <Group gap={4} wrap="nowrap">
          {keys.map(({ key, label, title }) => (
            <Button key={key} variant="default" size="compact-xs" title={title} disabled={sending} onClick={() => send({ key })}>
              {label}
            </Button>
          ))}
        </Group>
      </Group>
      {error && (
        <Text c="red" fz="xs" role="alert">
          {error}
        </Text>
      )}
      <Group gap="xs">
        {question !== null && (
          <Button variant="light" color="yellow" size="compact-xs" onClick={() => input.current?.focus()}>
            Waiting for input?
          </Button>
        )}
        <Text c="dimmed" fz="xs">
          Whether what you send shows up above, and in the log, is up to the program that reads it; a question for a password hides it.
        </Text>
      </Group>
    </div>
  )
}

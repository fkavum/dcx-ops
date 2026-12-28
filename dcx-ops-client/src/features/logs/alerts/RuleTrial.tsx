import { Button, Checkbox, Group, SegmentedControl, Select, Stack, Text, Textarea } from '@mantine/core'
import { useMutation } from '@tanstack/react-query'
import { useState } from 'react'
import { ErrorNote } from '../../../components/ErrorNote'
import { refKey, type LogRef } from '../selection'
import type { LogAlertConfig } from '../../../api/types'
import { labelOf, tryRule, type TriedRule } from './api'

const MAX_SHOWN = 300

/** As in the form: a number field may be empty. */
export type TrialFields = Pick<LogAlertConfig, 'pattern' | 'regex' | 'matchCase' | 'ignore'> & Record<'count' | 'withinMinutes' | 'cooldownMinutes', number | string>

/** Tries the rule of a form on lines: the last ones of a log it is about, or pasted ones. */
export function RuleTrial({ project, rule, sources }: { project: string; rule: TrialFields; sources: LogRef[] }) {
  const [from, setFrom] = useState<'log' | 'pasted'>('log')
  const [chosen, setChosen] = useState<string>()
  const [pasted, setPasted] = useState('')
  const [onlyMatches, setOnlyMatches] = useState(true)
  const source = sources.find((ref) => refKey(ref) === chosen) ?? sources[0]
  const [tried, setTried] = useState('')
  const now = JSON.stringify([rule, from, from === 'log' ? source && refKey(source) : pasted])
  const trial = useMutation({
    mutationFn: () => tryRule({ project, rule, ...(from === 'pasted' ? { lines: pasted.split('\n').filter((line) => line.trim()) } : { lines: null, ...source, project, last: 500 }) }),
    onMutate: () => setTried(now),
  })

  return (
    <div className="rule-trial">
      <Stack gap={6}>
        <Group gap="xs">
          <Text fz="sm" fw={600}>
            Try it
          </Text>
          <SegmentedControl
            size="xs"
            aria-label="Lines to try it on"
            value={from}
            onChange={(value) => setFrom(value as 'log' | 'pasted')}
            data={[
              { value: 'log', label: 'Last 500 lines of' },
              { value: 'pasted', label: 'Pasted lines' },
            ]}
          />
          {from === 'log' && (
            <Select
              aria-label="Log to try it on"
              w={260}
              allowDeselect={false}
              placeholder="No log"
              data={sources.map((ref) => ({ value: refKey(ref), label: labelOf(ref) }))}
              value={source ? refKey(source) : null}
              onChange={(value) => setChosen(value ?? undefined)}
            />
          )}
          <Button variant="default" disabled={!rule.pattern || (from === 'log' ? !source : !pasted.trim())} loading={trial.isPending} title="Nothing is sent or saved" onClick={() => trial.mutate()}>
            Try
          </Button>
          <Checkbox label="Only matches" checked={onlyMatches} onChange={(event) => setOnlyMatches(event.currentTarget.checked)} />
        </Group>
        {from === 'pasted' && <Textarea aria-label="Pasted lines" placeholder="Paste some lines of a log" autosize minRows={3} maxRows={8} value={pasted} onChange={(event) => setPasted(event.currentTarget.value)} styles={{ input: { fontFamily: 'monospace', whiteSpace: 'pre' } }} />}
        <ErrorNote error={trial.error} />
        {trial.data && !trial.isPending && <Result result={trial.data} onlyMatches={onlyMatches} isOld={tried !== now} />}
      </Stack>
    </div>
  )
}

function Result({ result: { problem, lines, matches, ignored, alerts, verdict }, onlyMatches, isOld }: { result: TriedRule; onlyMatches: boolean; isOld: boolean }) {
  if (problem) {
    return (
      <Text fz="sm" c="orange" role="status">
        {problem}
      </Text>
    )
  }
  const shown = lines.filter((line) => !onlyMatches || line.matches || line.ignored)
  return (
    <div style={{ opacity: isOld ? 0.55 : 1 }}>
      <Text fz="sm" role="status">
        <b>
          {matches} of {lines.length} lines match
        </b>
        {ignored > 0 && `, ${ignored} left out by “But not”`}.{' '}
        <Text span inherit c={alerts === 0 ? 'orange' : 'teal'}>
          {verdict}
        </Text>
        {isOld && ' The rule has changed since; try again.'}
      </Text>
      {shown.length > 0 && (
        <div className="rule-trial-lines">
          {shown.slice(-MAX_SHOWN).map(({ text, matches: isMatch, ignored: isIgnored, start, length }, index) => (
            <div key={index} className={isMatch ? 'match' : isIgnored ? 'ignored' : undefined}>
              {isMatch || isIgnored ? (
                <>
                  {text.slice(0, start)}
                  <mark>{text.slice(start, start + length)}</mark>
                  {text.slice(start + length)}
                </>
              ) : (
                text || ' '
              )}
            </div>
          ))}
        </div>
      )}
    </div>
  )
}

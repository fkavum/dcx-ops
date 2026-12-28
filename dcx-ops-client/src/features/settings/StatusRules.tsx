import { Button, Group, NumberInput, Stack, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import { useSaveStatusRules } from '../../api/notifications'
import type { StatusRulesConfig } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'

/** Until something is stored. */
const usual: StatusRulesConfig = { failures: 2, reminderHours: 6, certificateDays: [14, 7, 1] }

/** When something counts as down, for every item with a bell. */
export function StatusRules({ stored = usual }: { stored?: StatusRulesConfig }) {
  return <Form key={JSON.stringify(stored)} stored={stored} />
}

function Form({ stored }: { stored: StatusRulesConfig }) {
  const save = useSaveStatusRules()
  const [failures, setFailures] = useState<number | string>(stored.failures)
  const [hours, setHours] = useState<number | string>(stored.reminderHours)
  const [days, setDays] = useState(stored.certificateDays.join(', '))
  const words = days.split(/[\s,;]+/).filter(Boolean)
  const daysError = words.some((word) => !/^\d+$/.test(word)) ? 'Whole numbers, with commas between them' : undefined
  const form: StatusRulesConfig = { failures: Number(failures), reminderHours: Number(hours), certificateDays: words.map(Number) }
  const isChanged = JSON.stringify(form) !== JSON.stringify(stored)

  return (
    <form
      onSubmit={(event) => {
        event.preventDefault()
        save.mutate(form)
      }}
    >
      <Stack gap="xs">
        <Text fz="sm" fw={600}>
          When a status check leads to a message
        </Text>
        <Group gap="sm" align="flex-start">
          <NumberInput label="Failed checks in a row" description="Before something counts as down" w={210} min={1} max={20} allowDecimal={false} value={failures} onChange={setFailures} />
          <NumberInput label="Remind me every … hours" description="While it is still down. 0: never" w={210} min={0} max={720} allowDecimal={false} value={hours} onChange={setHours} />
          <TextInput label="Days before a certificate ends" description="One message for each number" w={230} value={days} error={daysError} onChange={(event) => setDays(event.currentTarget.value)} autoComplete="off" />
        </Group>
        <Group gap="xs">
          <Button type="submit" variant="default" disabled={!isChanged || !!daysError || failures === '' || hours === ''} loading={save.isPending}>
            Save
          </Button>
          <Text c="dimmed" fz="xs">
            What sends messages is chosen with the bell on the Status pages.
          </Text>
        </Group>
        <ErrorNote error={save.error} />
      </Stack>
    </form>
  )
}

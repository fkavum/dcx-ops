import { Alert, Button, Group, Text } from '@mantine/core'
import { useState } from 'react'
import { ErrorNote } from '../../components/ErrorNote'
import { formatSoon } from '../../components/format'
import { isOn, useHasChannel, useSetStatusNotify, useStatusNotify } from './notify'

const dismissedKey = 'dcx-ops.notify-hint-dismissed'

/** Above the status tables: that this PC has no network, and that a channel is set up but nothing uses it. */
export function NotifyNotes() {
  const state = useStatusNotify().data
  const hasChannel = useHasChannel()
  const set = useSetStatusNotify()
  const [dismissed, setDismissed] = useState(() => localStorage.getItem(dismissedKey) === 'yes')
  const production = state?.items.filter(({ isProduction }) => isProduction).map(({ id }) => id) ?? []

  return (
    <>
      {state?.offlineSince && (
        <Alert color="orange" py="xs">
          This PC seems to be without a network since {formatSoon(state.offlineSince)}. What fails elsewhere is not counted, and nobody is told about it.
        </Alert>
      )}
      {state && hasChannel && !dismissed && !state.items.some(isOn) && (
        <Alert color="blue" py="xs">
          <Group justify="space-between">
            <Text fz="sm" flex={1}>
              Nothing here tells you when it goes down. Click the bell of a line to switch it on{production.length > 0 ? ', or begin with production:' : '.'}
            </Text>
            <Group gap="xs">
              {production.length > 0 && (
                <Button loading={set.isPending} onClick={() => set.mutate({ ids: production, enabled: true })}>
                  Turn on for {production.length} production {production.length === 1 ? 'endpoint' : 'endpoints'}
                </Button>
              )}
              <Button
                variant="default"
                onClick={() => {
                  localStorage.setItem(dismissedKey, 'yes')
                  setDismissed(true)
                }}
              >
                Not now
              </Button>
            </Group>
          </Group>
          <ErrorNote error={set.error} />
        </Alert>
      )}
    </>
  )
}

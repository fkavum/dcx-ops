import { Button, Group, Text } from '@mantine/core'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import { Panel } from '../../components/Panel'
import { ExportDialog } from './ExportDialog'

export function TransferPanel() {
  const [exporting, setExporting] = useState(false)
  return (
    <Panel title="Export / Import" hint="Everything in one file, to set up another PC">
      <Group justify="space-between">
        <Text fz="sm" flex={1} miw={260}>
          The file holds the whole config with its passwords, the ssh keys, the trusted host keys, the terminal alias and the addresses of all
          repositories. The ssh keys, the S3 settings and the notification channels can be left out.
        </Text>
        <Group gap="xs">
          <Button onClick={() => setExporting(true)}>Export…</Button>
          <Button variant="default" component={Link} to="/general/settings/import">
            Import…
          </Button>
        </Group>
      </Group>
      <ExportDialog opened={exporting} onClose={() => setExporting(false)} />
    </Panel>
  )
}

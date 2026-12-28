import { Alert, Anchor, Button, List, Stack, Text } from '@mantine/core'
import { Link } from 'react-router-dom'
import type { AppConfig } from '../../api/types'
import { DataTable, type Column } from '../../components/DataTable'
import { Panel } from '../../components/Panel'
import { ReposPanel } from '../repos/ReposPanel'
import type { ImportResult, ImportStep } from './api'
import { ReviewList } from './ReviewList'

const marks: Record<ImportStep['state'], { text: string; color: string }> = {
  done: { text: '✓ done', color: 'teal' },
  unchanged: { text: '✓ was so already', color: 'teal' },
  failed: { text: '✗ failed', color: 'red' },
  skipped: { text: '– skipped', color: 'dimmed' },
}

const columns: Column<ImportStep>[] = [
  { key: 'title', title: 'Step', width: 210, render: (step) => step.title },
  {
    key: 'state',
    title: 'Result',
    width: 130,
    render: (step) => (
      <Text fz="sm" fw={600} c={marks[step.state].color}>
        {marks[step.state].text}
      </Text>
    ),
  },
  { key: 'detail', title: '', render: (step) => <Text fz="xs" style={{ overflowWrap: 'anywhere' }}>{step.detail}</Text> },
]

interface ImportResultPanelProps {
  config: AppConfig
  result: ImportResult
  isRetrying: boolean
  onRetry: () => void
  onRestart: () => void
}

export function ImportResultPanel({ config, result, isRetrying, onRetry, onRestart }: ImportResultPanelProps) {
  return (
    <>
      <Alert color={result.ok ? 'teal' : 'red'} py="xs" role="status" title={result.ok ? 'The setup is on this PC' : 'The import stopped half-way'}>
        {result.ok ? 'What is left to do is below.' : 'Nothing is lost: correct the cause and go on.'}
      </Alert>
      <Panel
        title="Steps"
        flush
        actions={
          <>
            {!result.ok && (
              <Button loading={isRetrying} onClick={onRetry}>
                Import again
              </Button>
            )}
            <Button variant="default" onClick={onRestart}>
              Another export
            </Button>
          </>
        }
      >
        <DataTable columns={columns} rows={result.steps} rowKey={(step) => step.title} />
      </Panel>
      {(result.todo.length > 0 || result.review.length > 0) && (
        <Panel title="Left to do">
          <Stack gap="xs">
            <List fz="sm">
              {result.todo.map((item) => (
                <List.Item key={item.text}>
                  {item.text}
                  {item.link && (
                    <>
                      {' '}
                      <Anchor component={Link} to={item.link} inherit>
                        {item.linkTitle}
                      </Anchor>
                    </>
                  )}
                </List.Item>
              ))}
            </List>
            {result.review.length > 0 && (
              <div>
                <Text fz="sm" fw={600} c="orange">
                  From the other PC, to check
                </Text>
                <ReviewList items={result.review} />
              </div>
            )}
          </Stack>
        </Panel>
      )}
      {result.ok && <ReposPanel config={config} />}
    </>
  )
}

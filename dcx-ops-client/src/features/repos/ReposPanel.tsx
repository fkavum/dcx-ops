import { Button, Stack, Text } from '@mantine/core'
import { useState } from 'react'
import type { AppConfig } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { Panel } from '../../components/Panel'
import { isRunning, toSetUp, useRepos, useSetUp } from './api'
import { FindReposDialog } from './FindReposDialog'
import { RepoList } from './RepoList'

/** Every repository of the config, and the button that brings the missing ones onto this PC. */
export function ReposPanel({ config }: { config: AppConfig }) {
  const report = useRepos()
  const setUp = useSetUp()
  const [finding, setFinding] = useState(false)
  const repos = report.data?.repos ?? []
  const missing = toSetUp(repos)
  const running = repos.filter(isRunning).length

  return (
    <Panel
      title="Repositories"
      hint="Missing ones are cloned into the projects root, with the app's own ssh key"
      actions={
        <>
          <Button variant="default" onClick={() => setFinding(true)}>
            Read from existing folders…
          </Button>
          <Button disabled={missing.length === 0 || !!report.data?.problem} loading={setUp.isPending} onClick={() => setUp.mutate(undefined)}>
            Set up all missing{missing.length > 0 && ` (${missing.length})`}
          </Button>
        </>
      }
    >
      <Stack gap="xs">
        <ErrorNote error={setUp.error ?? report.error} />
        {report.data?.problem && (
          <Text fz="sm" c="orange">
            {report.data.problem}
          </Text>
        )}
        {report.data && repos.length > 0 && (
          <Text fz="sm" role="status">
            {repos.filter((repo) => repo.state === 'ready').length} of {repos.length} are on this PC
            {running > 0 && `, ${running} being set up`}.
          </Text>
        )}
        {report.data && <RepoList config={config} repos={repos} />}
      </Stack>
      <FindReposDialog config={config} opened={finding} onClose={() => setFinding(false)} />
    </Panel>
  )
}

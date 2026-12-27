import { Box, Button, Stack, Text } from '@mantine/core'
import type { AppConfig, ProjectConfig } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { Panel } from '../../components/Panel'
import { reposOf, toSetUp, useRepos, useSetUp } from './api'
import { RepoList } from './RepoList'

/** Above the sections of a project, as long as something of it is not on this PC. */
export function ProjectReposNote({ config, project }: { config: AppConfig; project: ProjectConfig }) {
  const report = useRepos()
  const setUp = useSetUp()
  const open = reposOf(report.data?.repos ?? [], project.id).filter((repo) => repo.state !== 'ready')
  if (open.length === 0) return null

  const missing = toSetUp(open)
  return (
    <Box px="md" pt="sm" style={{ flexShrink: 0 }}>
      <Panel
        title={
          <Text span inherit c="orange">
            {project.name} is not complete on this PC
          </Text>
        }
        hint="Its scripts, logs and services need these folders"
        actions={
          <Button
            disabled={missing.length === 0 || !!report.data?.problem}
            loading={setUp.isPending}
            onClick={() => setUp.mutate(missing.map((repo) => repo.folder))}
          >
            Set up {project.name}
          </Button>
        }
      >
        <Stack gap="xs">
          {report.data?.problem && <Text fz="sm">{report.data.problem}</Text>}
          <ErrorNote error={setUp.error} />
          <RepoList config={config} repos={open} hideProject />
        </Stack>
      </Panel>
    </Box>
  )
}

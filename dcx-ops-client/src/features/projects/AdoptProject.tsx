import { Alert, Button, Group, List, Stack, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { useCheckedRequest } from '../../api/projectForm'
import { fieldError } from '../../api/projects'
import type { AppConfig } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { FolderField } from '../../components/FolderField'
import { Page } from '../../components/Page'
import { Panel } from '../../components/Panel'
import { createProject, useCatalogChanges, useProjectFolder } from './api'
import { RootFirst } from './NewProject'

/** For a repository that brings its dcx-ops.project.json. */
export function AdoptProject({ config }: { config: AppConfig }) {
  const navigate = useNavigate()
  const { create } = useCatalogChanges()
  const folder = useProjectFolder()
  const [file, setFile] = useState('')
  const [id, setId] = useState('')
  const request = { file, id: id.trim() || undefined, useExisting: true }
  const check = useCheckedRequest(file.trim() ? request : undefined, (sent) => createProject(sent, true))
  const error = create.error ?? check.error
  const found = error ? undefined : check.data?.project

  if (!config.projectsRoot) {
    return (
      <Page title="Adopt an existing definition file">
        <RootFirst />
      </Page>
    )
  }

  return (
    <Page title="Adopt an existing definition file">
      <div style={{ maxWidth: 760 }}>
        <form
          onSubmit={(event) => {
            event.preventDefault()
            if (check.isGood) create.mutate(request, { onSuccess: ({ project }) => navigate(`/projects/${project!.id}/services`) })
          }}
        >
          <Panel title="A project that brings its own settings" hint="Somebody keeps dcx-ops.project.json in the repository">
            <Stack gap="sm">
              <FolderField
                label="The file, or the folder it is in"
                description="Normally the top of the repository. In a folder, dcx-ops.project.json is looked for"
                placeholder="my-shop"
                value={file}
                error={fieldError(error, 'file')}
                relativeTo={folder}
                files
                onChange={(path) => {
                  setFile(path)
                  create.reset()
                }}
              />
              <TextInput label="Id" description="Empty: the one in the file. Only needed when it is taken here" placeholder={found?.id ?? 'as in the file'} value={id} error={fieldError(error, 'id')} onChange={(event) => setId(event.currentTarget.value)} autoComplete="off" spellCheck={false} />
              {found && check.data && (
                <Alert color="teal" py="xs" title={found.name}>
                  <Text fz="sm">
                    {found.services.length} services, {found.environments.length} environments, {found.scripts.length} scripts, {found.repos.length} repositories.
                  </Text>
                  {check.data.issues.length > 0 && (
                    <>
                      <Text fz="sm" mt={4}>
                        It can be added. To look at afterwards, for example hosts that this PC does not know by that name:
                      </Text>
                      <List fz="xs">
                        {check.data.issues.map((issue) => (
                          <List.Item key={issue.path + issue.message}>
                            {issue.where}: {issue.message}
                          </List.Item>
                        ))}
                      </List>
                    </>
                  )}
                </Alert>
              )}
              {!fieldError(error, 'file') && !fieldError(error, 'id') && <ErrorNote error={error} />}
              <Group justify="flex-end" gap="xs">
                <Button component={Link} to="/general/projects" variant="default">
                  Cancel
                </Button>
                <Button type="submit" disabled={!check.isGood} loading={create.isPending}>
                  Add the project
                </Button>
              </Group>
            </Stack>
          </Panel>
        </form>
      </div>
    </Page>
  )
}

import { Button, Checkbox, Group, MultiSelect, SimpleGrid, Stack, TextInput } from '@mantine/core'
import { useState } from 'react'
import { useProjectForm } from '../../api/projectForm'
import { useProjectChange } from '../../api/projects'
import type { AppConfig, ProjectConfig, RepoConfig } from '../../api/types'
import { FolderField } from '../../components/FolderField'
import { ErrorNote } from '../../components/ErrorNote'
import { Panel } from '../../components/Panel'
import { SaveBar } from '../../components/SaveBar'
import { FormDialog } from '../../components/FormDialog'
import { reposOf, useRepos } from '../repos/api'
import { FindReposDialog } from '../repos/FindReposDialog'
import { RepoList } from '../repos/RepoList'
import { useProjectFolder } from './api'
import { RemoveDialog } from './RemoveDialog'

/** The git repositories of one project: listed, cloned, added and changed. */
export function ProjectRepos({ config, project }: { config: AppConfig; project: ProjectConfig }) {
  const report = useRepos()
  const [finding, setFinding] = useState(false)
  const [editing, setEditing] = useState<{ repo?: RepoConfig }>()
  const [removing, setRemoving] = useState<string>()
  const change = useProjectChange()
  const others = [config.general, ...config.projects.filter(({ id }) => id !== project.id)].flatMap(({ repos }) => repos.map(({ folder }) => folder))

  return (
    <Panel
      title="Repositories"
      hint="What “Set up” clones on a PC that does not have them"
      actions={
        <>
          <Button variant="default" onClick={() => setFinding(true)}>
            Read from existing folders…
          </Button>
          <Button variant="default" onClick={() => setEditing({})}>
            Add repository…
          </Button>
        </>
      }
    >
      <Stack gap="xs">
        <ErrorNote error={report.error} />
        <RepoList
          config={config}
          repos={reposOf(report.data?.repos ?? [], project.id)}
          hideProject
          actions={({ folder, project: owner }) => {
            const repo = owner === project.id && project.repos.find((item) => item.folder === folder)
            return (
              repo && (
                <>
                  <Button size="compact-xs" variant="subtle" aria-label={`Edit ${folder}`} onClick={() => setEditing({ repo })}>
                    Edit…
                  </Button>
                  <Button size="compact-xs" variant="subtle" color="red" aria-label={`Remove ${folder}`} onClick={() => setRemoving(folder)}>
                    Remove…
                  </Button>
                </>
              )
            )
          }}
        />
        {(others.length > 0 || project.sharedRepos.length > 0) && (
          <MultiSelect
            label="Needs these too"
            description="Repositories that are listed under General or another project. Saved at once"
            maw={760}
            data={[...new Set([...others, ...project.sharedRepos])]}
            value={project.sharedRepos}
            disabled={change.isPending}
            error={change.error?.message}
            onChange={(sharedRepos) => change.mutate({ project: project.id, place: [], do: 'update', form: { sharedRepos } })}
          />
        )}
      </Stack>
      <FindReposDialog config={config} opened={finding} onClose={() => setFinding(false)} />
      {editing && <RepoDialog project={project} repo={editing.repo} onClose={() => setEditing(undefined)} />}
      {removing !== undefined && (
        <RemoveDialog project={project.id} place={['repos', removing]} what={`the repository ${removing}`} onClose={() => setRemoving(undefined)}>
          Only the entry here. The folder on this PC and the repository itself stay as they are.
        </RemoveDialog>
      )}
    </Panel>
  )
}

function RepoDialog({ project, repo, onClose }: { project: ProjectConfig; repo?: RepoConfig; onClose: () => void }) {
  const root = useProjectFolder()?.root
  const form = useProjectForm({
    project: project.id,
    place: repo ? ['repos', repo.folder] : ['repos'],
    isNew: !repo,
    initial: { url: repo?.url ?? '', folder: repo?.folder ?? '', branch: repo?.branch ?? '', submodules: repo?.submodules ?? false },
  })
  const { values, set, errorOf } = form
  return (
    <FormDialog title={repo ? `Edit ${repo.folder}` : `Add a repository to ${project.name}`} dirty={form.dirty} onClose={onClose}>
      <form
        onSubmit={(event) => {
          event.preventDefault()
          if (form.canSave) void form.save().then(onClose, () => {})
        }}
      >
        <Stack gap="sm">
          <TextInput data-autofocus label="Address" withAsterisk description="As for git clone. Over ssh the app’s own key is used" placeholder="git@github.com:owner/my-shop.git" value={values.url} error={errorOf('url')} onChange={(event) => set({ url: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
          <FolderField label="Folder" description="Below the projects root; made when it is cloned" placeholder="my-shop" value={values.folder} error={errorOf('folder')} relativeTo={root === undefined ? undefined : { base: root, root }} onChange={(folder) => set({ folder })} />
          <SimpleGrid cols={2} spacing="sm">
            <TextInput label="Branch" description="Checked out after cloning" placeholder="the default one" value={values.branch} error={errorOf('branch')} onChange={(event) => set({ branch: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
            <Group align="flex-end">
              <Checkbox label="Get its submodules too" checked={values.submodules} onChange={(event) => set({ submodules: event.currentTarget.checked })} />
            </Group>
          </SimpleGrid>
          <SaveBar problem={form.problem(['url', 'folder', 'branch'])} canSave={form.canSave} saving={form.saving} label={repo ? 'Save' : 'Add'} onCancel={onClose} />
        </Stack>
      </form>
    </FormDialog>
  )
}

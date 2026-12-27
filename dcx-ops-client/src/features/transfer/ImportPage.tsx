import { Anchor, Button, Text } from '@mantine/core'
import { useMutation } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import type { AppConfig } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { Page } from '../../components/Page'
import { Panel } from '../../components/Panel'
import { previewImport, useImport, type ImportPreview, type ImportRequest } from './api'
import { ImportPreviewPanel } from './ImportPreviewPanel'
import { ImportResultPanel } from './ImportResultPanel'
import { ImportSourcePanel, type ImportSource } from './ImportSourcePanel'

const requestFor = (source: ImportSource): ImportRequest => ({
  path: 'path' in source ? source.path : null,
  content: 'content' in source ? source.content : null,
  projectsRoot: null,
  createProjectsRoot: true,
  sshDir: null,
  keepOtherKeys: false,
  fingerprint: null,
})

/** Three steps on one page: hand over the export, look at what it changes, see what came of it. */
export function ImportPage({ config }: { config: AppConfig }) {
  const [label, setLabel] = useState('')
  const [request, setRequest] = useState<ImportRequest>()
  /** Kept while the same file is looked at again with other folders, and what was entered with it. */
  const [preview, setPreview] = useState<ImportPreview>()
  const look = useMutation({ mutationFn: previewImport, onSuccess: setPreview })
  const apply = useImport()

  function open(source: ImportSource) {
    setLabel(source.label)
    lookAt(requestFor(source))
  }

  function lookAt(next: ImportRequest) {
    setRequest(next)
    apply.reset()
    look.mutate(next)
  }

  function restart() {
    look.reset()
    setPreview(undefined)
    apply.reset()
    setRequest(undefined)
  }

  return (
    <Page
      title="Import a setup"
      actions={
        <Anchor component={Link} to="/general/settings" fz="sm">
          Back to Settings
        </Anchor>
      }
    >
      {!apply.data && (
        <>
          {/* Hidden, not removed: "Another export" brings it back with what was entered. */}
          <div hidden={!!preview}>
            <ImportSourcePanel isOpening={look.isPending} error={look.error} onOpen={open} />
          </div>
          {preview && (
            <Panel
              title="1. The export"
              hint={label}
              actions={
                <Button variant="default" onClick={restart}>
                  Another export
                </Button>
              }
            >
              <Text fz="sm">Read and understood. Nothing is changed yet.</Text>
            </Panel>
          )}
        </>
      )}
      {preview && <ErrorNote error={look.error} />}
      {!apply.data && preview && request && (
        <ImportPreviewPanel
          // A new form for another file, but not for another look at the same one.
          key={preview.fingerprint}
          preview={preview}
          request={request}
          isLooking={look.isPending}
          onLook={lookAt}
          onApply={(options) => apply.mutate({ ...options, fingerprint: preview.fingerprint })}
          isApplying={apply.isPending}
        />
      )}
      <ErrorNote error={apply.error} />
      {apply.data && (
        <ImportResultPanel config={config} result={apply.data} isRetrying={apply.isPending} onRetry={() => apply.mutate(apply.variables!)} onRestart={restart} />
      )}
    </Page>
  )
}

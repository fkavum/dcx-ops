import { Code, Stack, Text } from '@mantine/core'
import { api, ApiError } from '../../../api/client'
import { useCheckedRequest } from '../../../api/projectForm'

// Twins of Features/Services/ServiceContracts.cs.

interface PreviewStep {
  /** Null for what concerns the whole project. */
  service: string | null
  commandLine: string
  workingDirectory: string
  note: string | null
}

export interface PreviewRequest {
  stop?: boolean
  mode?: string
  service?: string
  /** Fields that are not saved, over the stored ones. */
  project?: object
  services?: Record<string, object>
  modes?: Record<string, object>
  /** Of the script that starts or stops everything. */
  args?: Record<string, string>
}

/** The command lines of a start or stop, saved or not, made by the code that runs them. */
export function CommandPreview({ project, request, title }: { project: string; request: PreviewRequest; title: string }) {
  const { data, error } = useCheckedRequest(request, (sent) => api.post<{ steps: PreviewStep[]; problem: string | null }>(`/services/${encodeURIComponent(project)}/preview`, sent))
  // The field says what is wrong with it.
  const problem = error instanceof ApiError && error.fields.length > 0 ? 'Shown again when the fields are right.' : (error?.message ?? data?.problem)
  return (
    <div className="command-preview" role="group" aria-label={title}>
      <Text fz="xs" fw={600} c="dimmed">
        {title}
      </Text>
      {problem ? (
        <Text fz="xs" c="orange" style={{ overflowWrap: 'anywhere' }}>
          {problem}
        </Text>
      ) : (
        <Stack gap={4}>
          {data?.steps.map((step, index) => (
            <div key={index}>
              {step.commandLine && (
                <Code block fz="xs" style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>
                  {step.commandLine}
                </Code>
              )}
              <Text fz="xs" c="dimmed" style={{ overflowWrap: 'anywhere' }}>
                {[request.service ? null : step.service, step.workingDirectory && `in ${step.workingDirectory}`, step.note].filter(Boolean).join(' · ')}
              </Text>
            </div>
          ))}
          {data?.steps.length === 0 && (
            <Text fz="xs" c="dimmed">
              Nothing would run.
            </Text>
          )}
        </Stack>
      )}
    </div>
  )
}

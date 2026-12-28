import { Autocomplete } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { api } from '../../../api/client'

// Twin of Features/Logs/ContainerList.cs.
interface ContainerListing {
  /** Why there is no list. */
  problem: string | null
  containers: { name: string; image: string; status: string }[]
}

interface ContainerFieldProps {
  /** Where it runs; null: this PC. Undefined: not known, so only typing. */
  host: string | null | undefined
  label?: string
  'aria-label'?: string
  description?: string
  withAsterisk?: boolean
  placeholder?: string
  value: string
  onChange: (name: string) => void
  error?: string
}

/** Name of a container: typed, or picked from those that exist on the host. The host is asked when the field is first used. */
export function ContainerField({ host, value, onChange, error, ...input }: ContainerFieldProps) {
  const [asked, setAsked] = useState(false)
  const list = useQuery({
    queryKey: ['containers', host],
    queryFn: () => api.post<ContainerListing>('/logs/containers', { host }),
    enabled: asked && host !== undefined,
    staleTime: 30_000,
    refetchOnWindowFocus: false,
  })
  const found = new Map(list.data?.containers.map((container) => [container.name, container]))
  const known = found.get(value.trim())
  const note = !asked || host === undefined ? undefined
    : list.isFetching ? 'Looking which containers there are…'
    : (list.data?.problem ?? list.error?.message) ? `Type the name; there is no list: ${list.data?.problem ?? list.error?.message}`
    : value.trim() ? (known ? `${known.image} · ${known.status}` : 'There is no container of this name right now')
    : `${found.size} to choose from`

  return (
    <Autocomplete
      {...input}
      value={value}
      error={error ?? undefined}
      onChange={onChange}
      onFocus={() => setAsked(true)}
      data={[...found.keys()]}
      limit={50}
      renderOption={({ option }) => (
        <span>
          {option.value} <span style={{ opacity: 0.6, fontSize: 11 }}>{found.get(option.value)?.status}</span>
        </span>
      )}
      autoComplete="off"
      spellCheck={false}
      inputWrapperOrder={['label', 'description', 'input', 'error']}
      inputContainer={(children) => (
        <>
          {children}
          {note && <span style={{ fontSize: 11, color: 'var(--mantine-color-dimmed)', overflowWrap: 'anywhere' }}>{note}</span>}
        </>
      )}
    />
  )
}

import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../../api/client'

// Twins of Features/Ssh/Contracts/SshAlias.cs; the fields are explained there.

export type AliasShell = 'zsh' | 'bash' | 'fish' | 'powerShell' | 'windowsPowerShell' | 'cmd'

export interface AliasShellStatus {
  id: AliasShell
  title: string
  state: 'notSet' | 'set' | 'outdated' | 'broken'
  files: string[]
  lines: string[]
  suggested: boolean
  note: string | null
  reload: string | null
}

export interface AliasStatus {
  name: string
  withCopy: boolean
  configFile: string
  configExists: boolean
  shells: AliasShellStatus[]
}

export interface AliasFileChange {
  path: string
  linkTarget: string | null
  action: 'createFile' | 'addBlock' | 'replaceBlock' | 'removeBlock' | 'deleteFile'
  text: string
  oldText: string | null
}

export interface AliasPlan {
  changes: AliasFileChange[]
  problems: string[]
  backupDir: string
}

export interface AliasRequest {
  name: string
  withCopy: boolean
  shells: AliasShell[]
}

const statusKey = ['ssh', 'alias']

export function useAliasStatus() {
  return useQuery({ queryKey: statusKey, queryFn: () => api.get<AliasStatus>('/ssh/alias') })
}

/** What a request would write; without shells, what removing the alias would. Always read again, because the files are the user's. */
export function useAliasPlan(request: AliasRequest) {
  const query = new URLSearchParams([['name', request.name], ['withCopy', String(request.withCopy)], ...request.shells.map((shell) => ['shells', shell])])
  return useQuery({
    queryKey: ['ssh', 'alias-plan', request],
    queryFn: () => api.get<AliasPlan>(`/ssh/alias/plan?${query}`),
    staleTime: 0,
    gcTime: 0,
    placeholderData: keepPreviousData,
  })
}

export function useAliasChanges() {
  const client = useQueryClient()
  const onSuccess = (status: AliasStatus) => client.setQueryData(statusKey, status)
  return {
    setAlias: useMutation({ mutationFn: (request: AliasRequest) => api.put<AliasStatus>('/ssh/alias', request), onSuccess }),
    removeAlias: useMutation({ mutationFn: () => api.delete<AliasStatus>('/ssh/alias'), onSuccess }),
  }
}

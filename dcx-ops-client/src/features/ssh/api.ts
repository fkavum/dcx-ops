import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, type Problem } from '../../api/client'
import type { HostKind, NotifyConfig } from '../../api/types'

// Twins of Features/Ssh/Contracts/SshSetup.cs; the fields are explained there.

export interface SshKeyInfo {
  name: string
  path: string
  publicKey: string
  type: string
  fingerprint: string
  /** For hosts that do not choose a key. */
  isDefault: boolean
  /** Names of the hosts that log in with it, chosen or by default. */
  usedBy: string[]
}

export interface SshHostStatus {
  name: string
  alias: string
  git: boolean
  target: string | null
  label: string | null
  description: string | null
  problem: string | null
  /** The key it uses, chosen or default. */
  key: string | null
  hasKey: boolean
  trustedKeys: { type: string; fingerprint: string }[]
  installOnServer: string | null
  installFromThisPc: string | null
}

export interface DcxInfo {
  path: string
  windows: boolean
  customDir: string | null
  gitSshCommand: string
}

export interface SshStatus {
  dir: string
  error: string | null
  keys: SshKeyInfo[]
  configUpToDate: boolean
  exposed: string[]
  hosts: SshHostStatus[]
  dcx: DcxInfo
}

export type KnownByPc = 'same' | 'different' | 'unknown'

export interface ScannedKey {
  type: string
  fingerprint: string
  knownByPc: KnownByPc
}

export interface HostScan {
  hostName: string
  keys: ScannedKey[]
  /** The app trusts the host already, with other keys. */
  changed: boolean
  /** The app trusts the host already, and nothing has changed. */
  trusted: boolean
  /** What this PC's own known_hosts says. */
  verdict: KnownByPc
  /** The name or address it has there. */
  knownAs: string | null
}

export interface SshResult {
  ok: boolean
  command: string
  output: string
  exitCode: number
  milliseconds: number
  /** What it means, in a sentence. */
  hint: string | null
  problem: Problem | null
}

/** Key files as text or as paths on this PC; the public part may be left out. */
export interface KeyFiles {
  privateKey: string
  privatePath: string
  publicKey: string
  publicPath: string
}

export interface HostForm {
  name: string
  kind: HostKind
  sshAlias: string
  address: string
  port: number
  user: string
  key: string
  projectsRoot: string
  description: string
  label: string
  /** Null leaves it as it is stored. */
  notify: NotifyConfig | null
}

const statusKey = ['ssh', 'status']
const hostPath = (name: string, action = '') => `/ssh/hosts/${encodeURIComponent(name)}${action && `/${action}`}`
const keyPath = (name: string, action = '') => `/ssh/keys/${encodeURIComponent(name)}${action && `/${action}`}`

export function useSshStatus() {
  return useQuery({ queryKey: statusKey, queryFn: () => api.get<SshStatus>('/ssh') })
}

/** The requests that change keys, hosts, the ssh config or the trusted hosts; each answers with the new status. */
export function useSshChanges() {
  const client = useQueryClient()
  const onSuccess = (status: SshStatus) => {
    client.setQueryData(statusKey, status)
    // Hosts and key names are in the app config, which other pages show too.
    void client.invalidateQueries({ queryKey: ['config'] })
    void client.invalidateQueries({ queryKey: ['ssh', 'alias'] }) // says whether there is an ssh config yet
    void client.invalidateQueries({ queryKey: ['status'] })
    void client.invalidateQueries({ queryKey: ['logs'] })
  }
  return {
    writeConfig: useMutation({ mutationFn: () => api.post<SshStatus>('/ssh/config'), onSuccess }),
    generateKey: useMutation({ mutationFn: (name: string) => api.post<SshStatus>('/ssh/keys/generate', { name }), onSuccess }),
    importKey: useMutation({
      mutationFn: (request: { name: string } & KeyFiles) => api.post<SshStatus>('/ssh/keys/import', request),
      onSuccess,
    }),
    renameKey: useMutation({
      mutationFn: ({ name, newName }: { name: string; newName: string }) => api.post<SshStatus>(keyPath(name, 'rename'), { name: newName }),
      onSuccess,
    }),
    setDefaultKey: useMutation({ mutationFn: (name: string) => api.post<SshStatus>(keyPath(name, 'default')), onSuccess }),
    deleteKey: useMutation({ mutationFn: (name: string) => api.delete<SshStatus>(keyPath(name)), onSuccess }),
    saveHost: useMutation({
      mutationFn: ({ original, form }: { original?: string; form: HostForm }) =>
        original === undefined ? api.post<SshStatus>('/ssh/hosts', form) : api.put<SshStatus>(hostPath(original), form),
      onSuccess,
    }),
    /** The only setting of this PC. */
    setHostLabel: useMutation({ mutationFn: ({ name, label }: { name: string; label: string }) => api.put<SshStatus>(hostPath(name, 'label'), { label }), onSuccess }),
    removeHost: useMutation({ mutationFn: (name: string) => api.delete<SshStatus>(hostPath(name)), onSuccess }),
    trust: useMutation({
      mutationFn: (scan: HostScan) =>
        api.post<SshStatus>(hostPath(scan.hostName, 'trust'), { fingerprints: scan.keys.map((key) => key.fingerprint) }),
      onSuccess,
    }),
  }
}

export const exportKey = (name: string, request: { folder: string; includePrivate: boolean; overwrite: boolean }) =>
  api.post<{ files: string[] }>(keyPath(name, 'export'), request)
export const scanHost = (name: string) => api.post<HostScan>(hostPath(name, 'scan'))
export const installKey = (name: string) => api.post<SshResult>(hostPath(name, 'install'))
export const testHost = (name: string) => api.post<SshResult>(hostPath(name, 'test'))

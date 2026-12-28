import { useEffect, useRef, useState } from 'react'
import { useAutoCheck, useCheck, useRounds, useStatus, type StatusEntry } from '../status/api'

// The state of a target is what the Status feature found; nothing here asks a server.

export const statusIdOf = (target: string) => `mysql/${target}`

export function useTargetStates() {
  const entries = new Map((useStatus().data ?? []).map((entry) => [entry.item.id, entry]))
  return (target: string | null | undefined): StatusEntry | undefined => entries.get(statusIdOf(target ?? ''))
}

/** Browsing goes another way than dumps, which need the mysql programs. */
export type TargetUse = 'browse' | 'dump'

/**
 * Known not to work. Not checked, or a check that could not tell, does not count. A missing database is no reason either: the others can be
 * browsed, and a dump restored into a new one.
 */
export function isBlocked(entry: StatusEntry | undefined, use: TargetUse) {
  const problem = entry?.result?.problem
  return !!problem && problem !== 'database' && !(problem === 'program' && use === 'browse')
}

/** Checks what is new, and what did not work again at once: people come back here after they have solved it. */
export function useTargetChecks(targets: string[]) {
  const ids = targets.map(statusIdOf)
  useAutoCheck({ ids })
  const { mutate } = useCheck()
  const rounds = useRounds().data
  const isOn = rounds && !rounds.paused && !rounds.isOff
  const failed = (useStatus().data ?? []).filter((entry) => ids.includes(entry.item.id) && entry.result?.problem).map(({ item }) => item.id)
  const isDone = useRef(false)
  const isLoaded = useStatus().isSuccess && ids.length > 0
  useEffect(() => {
    if (!isLoaded || !isOn || isDone.current) return
    isDone.current = true
    if (failed.length > 0) mutate({ ids: failed, maxAgeSeconds: 15 })
  }, [isLoaded, failed, isOn, mutate])
}

/** Whether to connect to a target. "Try anyway" counts for this target only. */
export function useTargetGate(target: string | null, use: TargetUse, initiallyTried = false) {
  const entry = useTargetStates()(target)
  const [tried, setTried] = useState(initiallyTried ? target : null)
  return { entry, isBlocked: isBlocked(entry, use) && tried !== target, tryAnyway: () => setTried(target) }
}

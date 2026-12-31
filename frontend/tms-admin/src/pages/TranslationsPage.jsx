import { useEffect, useEffectEvent, useMemo, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import api from '../api/client'
import TranslationTable from '../components/TranslationTable'
import AddKeyModal from '../components/AddKeyModal'
import ImportLanguageModal from '../components/ImportLanguageModal'
import CreateLanguageModal from '../components/CreateLanguageModal'
import CreateProjectModal from '../components/CreateProjectModal'
import SyncLanguagesModal from '../components/SyncLanguagesModal'
import AutoFillMissingModal from '../components/AutoFillMissingModal'
import ExportJsonModal from '../components/ExportJsonModal'
import HistoryModal from '../components/HistoryModal'
import NeedsAttentionModal from '../components/NeedsAttentionModal'
import GlossaryModal from '../components/GlossaryModal'
import ClaudeReviewModal from '../components/ClaudeReviewModal'
import ClaudeTranslateModal from '../components/ClaudeTranslateModal'
import TranslationQuotaModal from '../components/TranslationQuotaModal'
import { clearToken } from '../utils/auth'

let toastTimer = null

function TranslationsPage() {
  const navigate = useNavigate()
  const pageSize = 120
  const [projects, setProjects] = useState([])
  const [selectedProjectId, setSelectedProjectId] = useState('')
  const [rows, setRows] = useState([])
  const [languages, setLanguages] = useState([])
  const [availableLanguages, setAvailableLanguages] = useState([])
  const [searchTerm, setSearchTerm] = useState('')
  const [currentPage, setCurrentPage] = useState(1)
  const [totalKeys, setTotalKeys] = useState(0)
  const [loading, setLoading] = useState(true)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState('')
  const [toast, setToast] = useState('')
  const [showAddModal, setShowAddModal] = useState(false)
  const [showImportModal, setShowImportModal] = useState(false)
  const [showCreateLanguageModal, setShowCreateLanguageModal] = useState(false)
  const [showCreateProjectModal, setShowCreateProjectModal] = useState(false)
  const [showSyncLanguagesModal, setShowSyncLanguagesModal] = useState(false)
  const [showExportModal, setShowExportModal] = useState(false)
  const [showAutoFillModal, setShowAutoFillModal] = useState(false)
  const [showHistoryModal, setShowHistoryModal] = useState(false)
  const [showClaudeTranslateModal, setShowClaudeTranslateModal] = useState(false)
  const [showAttentionModal, setShowAttentionModal] = useState(false)
  const [showGlossaryModal, setShowGlossaryModal] = useState(false)
  const [showReviewModal, setShowReviewModal] = useState(false)
  const [showQuotaModal, setShowQuotaModal] = useState(false)
  const [automationSettings, setAutomationSettings] = useState(null)
  const [automationLoading, setAutomationLoading] = useState(false)
  const [automationSaving, setAutomationSaving] = useState(false)
  const [automationStatus, setAutomationStatus] = useState(null)
  const [automationStatusLoading, setAutomationStatusLoading] = useState(false)
  const [deleteLanguageCode, setDeleteLanguageCode] = useState('')
  const [automationForm, setAutomationForm] = useState({
    enabled: false,
    scheduleMinutes: 60,
    maxRequestsPerRun: 300,
  })
  const [quotaModalMode, setQuotaModalMode] = useState('quota')
  const [quotaModalMessage, setQuotaModalMessage] = useState('')
  const [coverageStats, setCoverageStats] = useState(null)
  const [coverageLoading, setCoverageLoading] = useState(false)
  const [showOnlyMissingRows, setShowOnlyMissingRows] = useState(false)
  const [autoFilling, setAutoFilling] = useState(false)
  const [exporting, setExporting] = useState(false)
  const [usageStats, setUsageStats] = useState(null)
  const [usageLoading, setUsageLoading] = useState(false)
  const [activeJob, setActiveJob] = useState(null)
  const [pollingJob, setPollingJob] = useState(false)
  const [cancelingJob, setCancelingJob] = useState(false)
  const [retryingJob, setRetryingJob] = useState(false)

  const selectedProject = useMemo(
    () => projects.find((project) => project.projectId === selectedProjectId),
    [projects, selectedProjectId],
  )

  const defaultLanguage = (selectedProject?.defaultLanguageCode || 'en').trim().toLowerCase()
  const targetLanguageOptions = availableLanguages.filter((language) => language !== defaultLanguage)
  // A language gets its column as soon as it is added, not only once it has a translation.
  const tableLanguages = Array.from(new Set([...languages, ...availableLanguages])).sort((a, b) => a.localeCompare(b))

  const tokenUsagePercent = usageStats
    ? Math.max(0, Math.min(100, usageStats.tpmUsagePercent ?? 0))
    : 0
  const requestUsagePercent = usageStats
    ? Math.max(0, Math.min(100, usageStats.rpdUsagePercent ?? 0))
    : 0
  const rpmUsagePercent = usageStats
    ? Math.max(0, Math.min(100, usageStats.rpmUsagePercent ?? 0))
    : 0

  // The loaders are recreated on every render, so effects reach them through effect events rather
  // than listing them as dependencies, which would refetch on every render.
  const onMount = useEffectEvent(() => {
    void loadProjects()
    void loadUsageStats()
    void loadAutomationStatus()
  })

  const onAutomationTick = useEffectEvent(() => {
    void loadAutomationStatus()
  })

  const onProjectViewChange = useEffectEvent((projectId, pageNumber, keySearch) => {
    void loadProjectLanguages(projectId)
    void loadTranslations(projectId, pageNumber, keySearch)
    void loadAutomationSettings(projectId)
  })

  const onJobFinished = useEffectEvent(async (projectId, pageNumber, keySearch, baseLanguageCode) => {
    await loadProjectLanguages(projectId)
    await loadTranslations(projectId, pageNumber, keySearch)
    await loadCoverageStats(projectId, baseLanguageCode)
    await loadUsageStats()
  })

  useEffect(() => {
    onMount()
  }, [])

  useEffect(() => {
    const intervalId = window.setInterval(() => {
      onAutomationTick()
    }, 30000)

    return () => {
      window.clearInterval(intervalId)
    }
  }, [])

  useEffect(() => {
    if (!selectedProjectId) {
      setRows([])
      setLanguages([])
      setAvailableLanguages([])
      setTotalKeys(0)
      setCoverageStats(null)
      setAutomationSettings(null)
      setDeleteLanguageCode('')
      return
    }

    onProjectViewChange(selectedProjectId, currentPage, searchTerm)
  }, [selectedProjectId, currentPage, searchTerm])

  useEffect(() => {
    setCurrentPage(1)
  }, [searchTerm])

  useEffect(() => {
    if (!selectedProjectId) {
      setCoverageStats(null)
      return
    }

    void loadCoverageStats(selectedProjectId, selectedProject?.defaultLanguageCode)
  }, [selectedProjectId, selectedProject?.defaultLanguageCode])

  useEffect(() => {
    if (!activeJob?.jobId) {
      setPollingJob(false)
      return
    }

    const currentStatus = String(activeJob.status || '').toLowerCase()
    if (currentStatus === 'completed' || currentStatus === 'failed' || currentStatus === 'canceled') {
      setPollingJob(false)
      return
    }

    let isCancelled = false
    let intervalId = null

    async function pollJob() {
      try {
        const response = await api.get(`/translations/auto-translate/jobs/${activeJob.jobId}`)
        const job = response.data ?? null
        if (!job || isCancelled) {
          return
        }

        setActiveJob(job)

        const status = String(job.status || '').toLowerCase()
        if (status === 'completed' || status === 'failed' || status === 'canceled') {
          if (intervalId) {
            window.clearInterval(intervalId)
          }

          setPollingJob(false)

          await onJobFinished(
            selectedProjectId,
            currentPage,
            searchTerm,
            selectedProject?.defaultLanguageCode,
          )

          const failedCount = Array.isArray(job.failedChunks) ? job.failedChunks.length : 0
          const writtenCells = Number(job.inserted ?? 0) + Number(job.updated ?? 0)
          const skippedCells = Number(job.skipped ?? 0)

          if (status === 'failed') {
            setError(
              failedCount > 0
                ? `Auto-fill failed. ${failedCount} chunk(s) failed. Please retry in a few minutes.`
                : job.error || 'Auto-fill failed. Please retry in a few minutes.',
            )
            return
          }

          if (status === 'canceled') {
            setError('Auto-fill job was canceled.')
            return
          }

          if (failedCount > 0) {
            setError(`Auto-fill completed with partial success. ${failedCount} chunk(s) failed.`)
          }

          setToast(`Auto-fill complete: ${writtenCells} cells written, ${skippedCells} skipped.`)
          clearToastSoon()
        }
      } catch {
        if (!isCancelled) {
          setPollingJob(false)
        }
      }
    }

    setPollingJob(true)
    void pollJob()
    intervalId = window.setInterval(() => {
      void pollJob()
    }, 2500)

    return () => {
      isCancelled = true
      if (intervalId) {
        window.clearInterval(intervalId)
      }
    }
  }, [
    activeJob?.jobId,
    activeJob?.status,
    currentPage,
    searchTerm,
    selectedProject?.defaultLanguageCode,
    selectedProjectId,
  ])

  async function loadProjects() {
    setLoading(true)
    setError('')

    try {
      const response = await api.get('/projects', {
        params: { page: 1, pageSize: 200 },
      })

      const fetchedProjects = response.data?.items ?? []
      setProjects(fetchedProjects)

      if (fetchedProjects.length > 0) {
        setSelectedProjectId((current) => current || fetchedProjects[0].projectId)
      }
    } catch (requestError) {
      handleRequestError(requestError, 'Failed to load projects.')
    } finally {
      setLoading(false)
    }
  }

  // quiet keeps the table on screen, so a cell save does not lose the scroll position.
  async function loadTranslations(projectId, pageNumber, keySearch = '', { quiet = false } = {}) {
    if (!quiet) {
      setLoading(true)
    }
    setError('')

    try {
      const response = await api.get('/translations/all', {
        params: {
          projectId,
          page: pageNumber,
          pageSize,
          search: keySearch.trim() || undefined,
        },
      })

      const items = response.data?.items ?? []
      const total = response.data?.total ?? 0
      setTotalKeys(total)

      const grouped = new Map()
      const languageSet = new Set()

      for (const item of items) {
        languageSet.add(item.languageCode)

        if (!grouped.has(item.key)) {
          grouped.set(item.key, { values: {}, outdated: {} })
        }

        const row = grouped.get(item.key)
        row.values[item.languageCode] = item.value ?? ''
        row.outdated[item.languageCode] = Boolean(item.isOutdated)
      }

      const sortedLanguages = Array.from(languageSet).sort((a, b) => a.localeCompare(b))
      const sortedRows = Array.from(grouped.entries())
        .map(([key, row]) => ({ key, note: response.data?.notes?.[key] ?? '', ...row }))
        .sort((a, b) => a.key.localeCompare(b.key))

      setLanguages(sortedLanguages)
      setRows(sortedRows)
    } catch (requestError) {
      handleRequestError(requestError, 'Failed to load translations.')
    } finally {
      setLoading(false)
    }
  }

  async function loadProjectLanguages(projectId) {
    try {
      const response = await api.get('/translations/languages', {
        params: { projectId },
      })

      const fetchedLanguages = response.data?.languages ?? []
      setAvailableLanguages(fetchedLanguages)

      const baseLanguage = (selectedProject?.defaultLanguageCode || 'en').trim().toLowerCase()
      const deletable = fetchedLanguages
        .map((language) => String(language).trim().toLowerCase())
        .filter((language) => language && language !== baseLanguage)

      setDeleteLanguageCode((current) => current || deletable[0] || '')
    } catch (requestError) {
      handleRequestError(requestError, 'Failed to load available languages.')
    }
  }

  async function loadAutomationSettings(projectId) {
    setAutomationLoading(true)

    try {
      const response = await api.get(`/projects/${projectId}/automation`)
      const data = response.data ?? null
      setAutomationSettings(data)
      if (data) {
        setAutomationForm({
          enabled: Boolean(data.autoTranslateEnabled),
          scheduleMinutes: Number(data.scheduleMinutes ?? 60),
          maxRequestsPerRun: Number(data.maxRequestsPerRun ?? 300),
        })
      }
    } catch (requestError) {
      handleRequestError(requestError, 'Failed to load automation settings.')
    } finally {
      setAutomationLoading(false)
    }
  }

  async function loadAutomationStatus() {
    setAutomationStatusLoading(true)

    try {
      const response = await api.get('/automation/status')
      setAutomationStatus(response.data ?? null)
    } catch (requestError) {
      handleRequestError(requestError, 'Failed to load automation status.')
    } finally {
      setAutomationStatusLoading(false)
    }
  }

  async function loadCoverageStats(projectId, baseLanguageCode) {
    setCoverageLoading(true)

    try {
      const response = await api.get('/translations/stats/missing', {
        params: {
          projectId,
          baseLanguageCode: (baseLanguageCode || 'en').trim().toLowerCase(),
        },
      })

      setCoverageStats(response.data ?? null)
    } catch {
      setCoverageStats(null)
    } finally {
      setCoverageLoading(false)
    }
  }

  async function loadUsageStats() {
    setUsageLoading(true)

    try {
      const response = await api.get('/translations/usage')
      setUsageStats(response.data ?? null)
    } catch {
      setUsageStats(null)
    } finally {
      setUsageLoading(false)
    }
  }

  async function upsertTranslation(key, languageCode, value) {
    if (!selectedProjectId) {
      return
    }

    setSaving(true)
    setError('')

    try {
      await api.post('/translations', {
        projectId: selectedProjectId,
        key: key.trim(),
        languageCode: languageCode.trim().toLowerCase(),
        value: value.trim(),
      })

      setRows((currentRows) =>
        currentRows.map((row) =>
          row.key === key
            ? {
                ...row,
                values: {
                  ...row.values,
                  [languageCode]: value.trim(),
                },
              }
            : row,
        ),
      )

      if (!languages.includes(languageCode)) {
        setLanguages((current) => [...current, languageCode].sort((a, b) => a.localeCompare(b)))
      }

      setToast(`Saved ${key} (${languageCode})`)
      clearToastSoon()

      await loadTranslations(selectedProjectId, currentPage, searchTerm, { quiet: true })
      await loadCoverageStats(selectedProjectId, selectedProject?.defaultLanguageCode)
    } catch (requestError) {
      handleRequestError(requestError, `Failed to save ${key} (${languageCode}).`)
      throw requestError
    } finally {
      setSaving(false)
    }
  }

  async function createKey({ key, languageCode, value }) {
    await upsertTranslation(key, languageCode, value)

    setRows((currentRows) => {
      const exists = currentRows.some((row) => row.key === key)
      if (exists) {
        return currentRows
      }

      const nextRows = [
        ...currentRows,
        {
          key,
          values: {
            [languageCode]: value,
          },
        },
      ]

      return nextRows.sort((a, b) => a.key.localeCompare(b.key))
    })
  }

  async function importFlatJson({ languageCode, file }) {
    if (!selectedProjectId) {
      throw new Error('Please select a project before importing.')
    }

    const formData = new FormData()
    formData.append('projectId', selectedProjectId)
    formData.append('languageCode', languageCode)
    formData.append('file', file)

    const response = await api.post('/translations/import-flat-json', formData)
    const result = response.data ?? {}

    setToast(
      `Import complete (${languageCode}): inserted ${result.inserted ?? 0}, updated ${result.updated ?? 0}, skipped ${result.skipped ?? 0}`,
    )
    clearToastSoon()

    await loadProjectLanguages(selectedProjectId)
    await loadTranslations(selectedProjectId, currentPage)
    await loadCoverageStats(selectedProjectId, selectedProject?.defaultLanguageCode)
    await loadUsageStats()
  }

  async function createProject(request) {
    const { data } = await api.post('/projects', request)
    await loadProjects()
    setAvailableLanguages([])
    setCurrentPage(1)
    setSelectedProjectId(data.projectId)
    return data
  }

  async function createLanguage({ languageCode }) {
    if (!selectedProjectId) {
      throw new Error('Please select a project before adding a language.')
    }

    setSaving(true)
    setError('')

    try {
      const response = await api.post('/translations/languages', {
        projectId: selectedProjectId,
        languageCode: languageCode.trim().toLowerCase(),
      })

      const status = response.data?.status || 'created'
      const message = status === 'exists'
        ? `Language ${languageCode} is already registered.`
        : `Language ${languageCode} registered.`

      setToast(message)
      clearToastSoon()

      await loadProjectLanguages(selectedProjectId)
      await loadCoverageStats(selectedProjectId, selectedProject?.defaultLanguageCode)
    } catch (requestError) {
      handleRequestError(requestError, 'Failed to add language.')
      throw requestError
    } finally {
      setSaving(false)
    }
  }

  async function deleteLanguage() {
    if (!selectedProjectId) {
      return
    }

    if (!deleteLanguageCode) {
      setError('Select a language to delete.')
      return
    }

    if (deleteLanguageCode === baseLanguageCode) {
      setError('Cannot delete the base language.')
      return
    }

    const confirmDelete = window.confirm(
      `Delete all translations for ${deleteLanguageCode} in this project? This cannot be undone.`,
    )

    if (!confirmDelete) {
      return
    }

    setSaving(true)
    setError('')

    try {
      await api.delete('/translations/languages', {
        params: { projectId: selectedProjectId, languageCode: deleteLanguageCode },
      })

      setToast(`Deleted language ${deleteLanguageCode}.`)
      clearToastSoon()

      await loadProjectLanguages(selectedProjectId)
      await loadTranslations(selectedProjectId, currentPage, searchTerm)
      await loadCoverageStats(selectedProjectId, selectedProject?.defaultLanguageCode)
    } catch (requestError) {
      handleRequestError(requestError, 'Failed to delete language.')
    } finally {
      setSaving(false)
    }
  }

  async function deleteKey(key) {
    if (!selectedProjectId) {
      return
    }

    setSaving(true)
    setError('')

    try {
      await api.delete('/translations/keys', {
        params: { projectId: selectedProjectId, key },
      })

      setToast(`Deleted key ${key}.`)
      clearToastSoon()

      await loadTranslations(selectedProjectId, currentPage, searchTerm)
      await loadCoverageStats(selectedProjectId, selectedProject?.defaultLanguageCode)
    } catch (requestError) {
      handleRequestError(requestError, `Failed to delete key ${key}.`)
    } finally {
      setSaving(false)
    }
  }

  async function autoFillMissingTranslations(targetLanguages) {
    if (!selectedProjectId) {
      throw new Error('Please select a project first.')
    }

    const normalizedBaseLanguage = (selectedProject?.defaultLanguageCode || 'en').trim().toLowerCase()
    const normalizedTargets = Array.from(
      new Set(
        targetLanguages
          .map((language) => language.trim().toLowerCase())
          .filter((language) => language && language !== normalizedBaseLanguage),
      ),
    )

    if (normalizedTargets.length === 0) {
      throw new Error('Select at least one valid target language.')
    }

    setAutoFilling(true)
    setError('')

    try {
      const sourceResponse = await api.get('/translations/missing-source-texts', {
        params: {
          projectId: selectedProjectId,
          baseLanguageCode: normalizedBaseLanguage,
          targetLanguages: normalizedTargets,
        },
      })

      const texts = sourceResponse.data?.texts ?? {}
      const totalMissingKeys = Number(sourceResponse.data?.totalKeys ?? Object.keys(texts).length)

      if (totalMissingKeys === 0) {
        throw new Error('Nothing to translate: no missing or outdated machine translations in the selected languages.')
      }

      const jobId = await queueTranslationJob(texts, normalizedTargets)

      setToast(`Auto-fill queued for ${totalMissingKeys} keys. Job ${jobId.slice(0, 8)} is processing in background.`)
      clearToastSoon()
    } catch (requestError) {
      if (requestError?.response?.status === 401) {
        handleRequestError(requestError, 'Session expired while auto-filling translations.')
        throw requestError
      }

      handleRequestError(requestError, 'Failed to auto-fill missing translations.')
      throw requestError
    } finally {
      setAutoFilling(false)
    }
  }

  async function exportFlatJson({ mode, languages: selectedLanguages }) {
    if (!selectedProjectId) {
      throw new Error('Please select a project first.')
    }

    const normalizedMode = mode === 'missing' ? 'missing' : 'complete'

    try {
      setExporting(true)
      const response = await api.get('/translations/export-flat-json', {
        params: {
          projectId: selectedProjectId,
          mode: normalizedMode,
          baseLanguageCode: (selectedProject?.defaultLanguageCode || 'en').trim().toLowerCase(),
        },
      })

      const files = response.data?.files ?? {}
      const projectName = String(response.data?.projectName || selectedProject?.name || selectedProjectId)
      const safeProjectName = projectName.replace(/[^a-zA-Z0-9-_]/g, '_')

      const requestedLanguages = Array.isArray(selectedLanguages) && selectedLanguages.length > 0
        ? selectedLanguages.map((language) => String(language).trim().toLowerCase())
        : Object.keys(files)

      const dedupedRequestedLanguages = Array.from(new Set(requestedLanguages))

      const fileEntries = dedupedRequestedLanguages
        .filter((language) => files[language])
        .map((language) => [language, files[language]])

      if (fileEntries.length === 0) {
        throw new Error('No files available for export.')
      }

      for (const [languageCode, data] of fileEntries) {
        const content = `${JSON.stringify(data ?? {}, null, 2)}\n`
        const blob = new Blob([content], { type: 'application/json' })
        const url = URL.createObjectURL(blob)
        const link = document.createElement('a')
        link.href = url
        link.download = `${safeProjectName}.${languageCode}.${normalizedMode}.flat.json`
        document.body.appendChild(link)
        link.click()
        document.body.removeChild(link)
        URL.revokeObjectURL(url)

        // Chromium browsers throttle/block bursts of automatic downloads;
        // spacing them out keeps every file (up to 25+) from being dropped silently.
        await new Promise((resolve) => setTimeout(resolve, 400))
      }

      setToast(
        normalizedMode === 'missing'
          ? `Exported missing-only flattened JSON for ${fileEntries.length} language(s).`
          : `Exported complete flattened JSON for ${fileEntries.length} language(s).`,
      )
      clearToastSoon()
    } catch (requestError) {
      handleRequestError(requestError, 'Failed to export flattened JSON files.')
      throw requestError
    } finally {
      setExporting(false)
    }
  }

  async function cancelActiveTranslationJob() {
    if (!activeJob?.jobId) {
      return
    }

    setCancelingJob(true)
    setError('')

    try {
      await api.post(`/translations/auto-translate/jobs/${activeJob.jobId}/cancel`)

      setActiveJob((current) =>
        current
          ? {
              ...current,
              status: 'Canceled',
            }
          : current,
      )

      setPollingJob(false)
      setToast(`Auto-translate job ${String(activeJob.jobId).slice(0, 8)} canceled.`)
      clearToastSoon()

      await loadProjectLanguages(selectedProjectId)
      await loadTranslations(selectedProjectId, currentPage, searchTerm)
      await loadCoverageStats(selectedProjectId, selectedProject?.defaultLanguageCode)
      await loadUsageStats()
    } catch (requestError) {
      handleRequestError(requestError, 'Failed to cancel auto-translate job.')
    } finally {
      setCancelingJob(false)
    }
  }

  async function retryFailedTranslations() {
    setRetryingJob(true)
    setError('')

    try {
      const response = await api.post(
        `/translations/auto-translate/jobs/${activeJob.jobId}/retry-failed`,
      )
      const job = response.data ?? {}

      // The API answers 200 without a new job when nothing is left to retry.
      if (response.status === 202) {
        setActiveJob({ jobId: job.jobId, status: 'Queued', totalChunks: 0, processedChunks: 0 })
      }

      setToast(job.message || 'Retry queued.')
      clearToastSoon()
    } catch (requestError) {
      handleRequestError(requestError, 'Failed to retry the failed translations.')
    } finally {
      setRetryingJob(false)
    }
  }

  async function queueTranslationJob(texts, targetLanguages) {
    const response = await api.post('/translations/auto-translate/batch', {
      projectId: selectedProjectId,
      texts,
      targetLanguages,
    })
    const job = response.data ?? {}

    if (!job.jobId) {
      throw new Error('The translation job could not be queued. Please try again.')
    }

    setActiveJob({
      jobId: job.jobId,
      status: String(job.status || 'Queued'),
      totalChunks: Number(job.totalChunks ?? 0),
      processedChunks: Number(job.processedChunks ?? 0),
      totalKeys: Number(job.totalKeys ?? Object.keys(texts).length),
    })

    return job.jobId
  }

  async function reloadView() {
    await loadTranslations(selectedProjectId, currentPage, searchTerm, { quiet: true })
    await loadCoverageStats(selectedProjectId, selectedProject?.defaultLanguageCode)
  }

  async function editNote(row) {
    const note = window.prompt(
      `Where is "${row.key}" used? Gemini and Claude read this note. Leave it empty to remove it.`,
      row.note,
    )
    if (note === null) {
      return
    }

    try {
      await api.put(`/projects/${selectedProjectId}/notes`, { key: row.key, note })
      await loadTranslations(selectedProjectId, currentPage, searchTerm, { quiet: true })
    } catch (requestError) {
      handleRequestError(requestError, `Failed to save the note for ${row.key}.`)
    }
  }

  async function retranslateOutdated() {
    const count = coverageStats?.outdatedUnknownOrigin ?? 0
    if (!window.confirm(`Replace ${count} outdated translation(s) with new machine translations? You can undo this under Recent changes.`)) {
      return
    }

    try {
      await api.post('/translations/outdated/allow-retranslation', null, {
        params: { projectId: selectedProjectId },
      })
      await loadCoverageStats(selectedProjectId, selectedProject?.defaultLanguageCode)
      await autoFillMissingTranslations(availableLanguages)
    } catch (requestError) {
      handleRequestError(requestError, 'Failed to re-translate outdated texts.')
    }
  }

  async function handleUndone({ restored = 0, skipped = 0 }) {
    setToast(
      skipped > 0
        ? `Restored ${restored} cell(s). Kept ${skipped} that changed again later.`
        : `Restored ${restored} cell(s).`,
    )
    clearToastSoon()

    await loadProjectLanguages(selectedProjectId)
    await loadTranslations(selectedProjectId, currentPage, searchTerm)
    await loadCoverageStats(selectedProjectId, selectedProject?.defaultLanguageCode)
  }

  async function saveAutomationSettings() {
    if (!selectedProjectId) {
      return
    }

    setAutomationSaving(true)
    setError('')

    try {
      const payload = {
        autoTranslateEnabled: automationForm.enabled,
        scheduleMinutes: Number(automationForm.scheduleMinutes) || 60,
        maxRequestsPerRun: Number(automationForm.maxRequestsPerRun) || 300,
      }

      const response = await api.put(`/projects/${selectedProjectId}/automation`, payload)
      const data = response.data ?? null
      setAutomationSettings(data)
      setToast('Automation settings saved.')
      clearToastSoon()
    } catch (requestError) {
      handleRequestError(requestError, 'Failed to save automation settings.')
    } finally {
      setAutomationSaving(false)
    }
  }

  function clearToastSoon() {
    window.clearTimeout(toastTimer)
    toastTimer = window.setTimeout(() => setToast(''), 1800)
  }

  function formatRunTime(value) {
    if (!value) {
      return 'Not scheduled'
    }

    const rawValue = String(value)
    const hasTimezone = /([zZ]|[+-]\d{2}:\d{2})$/.test(rawValue)
    const normalizedValue = hasTimezone ? rawValue : `${rawValue}Z`
    const parsed = new Date(normalizedValue)
    if (Number.isNaN(parsed.getTime())) {
      return 'Not scheduled'
    }

    return parsed.toLocaleString()
  }

  function handleRequestError(requestError, fallbackMessage) {
    if (requestError?.response?.status === 401) {
      clearToken()
      navigate('/tms-login', { replace: true })
      return
    }

    const responseStatus = requestError?.response?.status
    const providerDetail = String(
      requestError?.response?.data?.detail ||
      requestError?.response?.data?.message ||
      requestError?.response?.data?.title ||
      requestError?.response?.data ||
      '',
    ).toLowerCase()

    const isProviderHighDemand =
      responseStatus === 503 ||
      providerDetail.includes('currently experiencing high demand') ||
      providerDetail.includes('"status": "unavailable"') ||
      providerDetail.includes('status":"unavailable"')

    if (isProviderHighDemand) {
      setError('')
      setQuotaModalMode('high-demand')
      setQuotaModalMessage('Translation service is currently experiencing high demand. Please try again later.')
      setShowQuotaModal(true)
      return
    }

    if (responseStatus === 429) {
      const serverMessage =
        requestError?.response?.data?.message ||
        requestError?.response?.data?.title ||
        requestError?.response?.data?.detail ||
        requestError?.response?.data ||
        ''

      setError('')
      setQuotaModalMode('quota')
      setQuotaModalMessage(
        serverMessage
          ? String(serverMessage)
          : 'The free quota was reached for this translation request.',
      )
      setShowQuotaModal(true)
      return
    }

    const serverMessage =
      requestError?.response?.data?.message ||
      requestError?.response?.data?.title ||
      requestError?.response?.data?.detail ||
      requestError?.response?.data ||
      ''

    setError(serverMessage ? `${fallbackMessage} ${serverMessage}` : fallbackMessage)
  }

  const baseLanguageCode = (selectedProject?.defaultLanguageCode || 'en').trim().toLowerCase()
  const deletableLanguages = availableLanguages
    .map((language) => String(language).trim().toLowerCase())
    .filter((language) => language && language !== baseLanguageCode)

  const visibleRows = showOnlyMissingRows
    ? rows.filter((row) => tableLanguages.some((language) => !String(row.values[language] ?? '').trim()))
    : rows
  const totalPages = Math.max(1, Math.ceil(totalKeys / pageSize))
  const missingRowCount = rows.filter((row) =>
    tableLanguages.some((language) => !String(row.values[language] ?? '').trim()),
  ).length

  return (
    <div className="page-wrap">
      <header className="page-header">
        <div>
          <h1>Translation Management</h1>
          <p>View, edit, and add translation keys across languages.</p>
        </div>

        <button
          className="secondary"
          onClick={() => {
            clearToken()
            navigate('/tms-login', { replace: true })
          }}
        >
          Logout
        </button>
      </header>

      <section className="toolbar">
        <label>
          Project
          <select
            value={selectedProjectId}
            onChange={(event) => {
              setSelectedProjectId(event.target.value)
              setAvailableLanguages([])
              setCurrentPage(1)
            }}
          >
            {projects.map((project) => (
              <option key={project.projectId} value={project.projectId}>
                {project.name}
              </option>
            ))}
          </select>
        </label>

        <label>
          Search key
          <input
            value={searchTerm}
            onChange={(event) => setSearchTerm(event.target.value)}
            placeholder="auth.login.title"
          />
        </label>

        <div className="toolbar-actions">
          <button className="secondary" onClick={() => setShowCreateProjectModal(true)}>
            New project
          </button>

          <button
            className={showOnlyMissingRows ? 'secondary active-toggle' : 'secondary'}
            onClick={() => setShowOnlyMissingRows((current) => !current)}
            disabled={!selectedProjectId || rows.length === 0}
          >
            {showOnlyMissingRows ? 'Showing missing only' : 'Show missing only'}
            {missingRowCount > 0 ? ` (${missingRowCount})` : ''}
          </button>

          <button
            className="secondary"
            onClick={() => setShowImportModal(true)}
            disabled={!selectedProjectId}
          >
            Import JSON
          </button>

          <button
            className="secondary"
            onClick={() => setShowCreateLanguageModal(true)}
            disabled={!selectedProjectId}
          >
            Add language
          </button>

          <button
            className="secondary"
            onClick={() => setShowSyncLanguagesModal(true)}
            disabled={!selectedProject || projects.length < 2}
          >
            Sync languages
          </button>

          <button
            className="secondary"
            onClick={() => setShowExportModal(true)}
            disabled={!selectedProjectId}
          >
            Export JSON
          </button>

          <button
            className="secondary"
            onClick={() => setShowAutoFillModal(true)}
            disabled={!selectedProjectId || autoFilling || usageStats?.isLimitReached}
          >
            Auto-fill missing
          </button>

          <button
            className="secondary"
            onClick={() => setShowAttentionModal(true)}
            disabled={!selectedProjectId}
          >
            Needs attention
          </button>

          <button
            className="secondary"
            onClick={() => setShowGlossaryModal(true)}
            disabled={!selectedProjectId}
          >
            Glossary
          </button>

          <button
            className="secondary"
            onClick={() => setShowClaudeTranslateModal(true)}
            disabled={!selectedProjectId}
          >
            Translate with Claude
          </button>

          <button
            className="secondary"
            onClick={() => setShowReviewModal(true)}
            disabled={!selectedProjectId}
          >
            Claude review
          </button>

          <button
            className="secondary"
            onClick={() => setShowHistoryModal(true)}
            disabled={!selectedProjectId}
          >
            Recent changes
          </button>

          <button onClick={() => setShowAddModal(true)} disabled={!selectedProjectId}>
            + Add Key
          </button>

          <div className="inline-field">
            <select
              value={deleteLanguageCode}
              onChange={(event) => setDeleteLanguageCode(event.target.value)}
              disabled={!selectedProjectId || deletableLanguages.length === 0}
              aria-label="Language to delete"
            >
              {deletableLanguages.map((language) => (
                <option key={language} value={language}>
                  {language}
                </option>
              ))}
            </select>
            <button
              type="button"
              className="danger"
              onClick={deleteLanguage}
              disabled={!selectedProjectId || !deleteLanguageCode || deletableLanguages.length === 0}
            >
              Delete language
            </button>
          </div>
        </div>
      </section>

      {selectedProjectId && (
        <section className="automation-panel">
          <div className="automation-head">
            <div>
              <h3>Auto-translate schedule</h3>
              <p>Automatically queue translation jobs for missing keys.</p>
            </div>
            <button
              className="secondary"
              onClick={saveAutomationSettings}
              disabled={automationSaving || automationLoading}
            >
              {automationSaving ? 'Saving...' : 'Save settings'}
            </button>
          </div>

          <div className="automation-grid">
            <label>
              Enabled
              <select
                value={automationForm.enabled ? 'enabled' : 'disabled'}
                onChange={(event) =>
                  setAutomationForm((current) => ({
                    ...current,
                    enabled: event.target.value === 'enabled',
                  }))
                }
              >
                <option value="enabled">Enabled</option>
                <option value="disabled">Disabled</option>
              </select>
            </label>

            <label>
              Schedule (minutes)
              <input
                type="number"
                min="5"
                max="1440"
                value={automationForm.scheduleMinutes}
                onChange={(event) =>
                  setAutomationForm((current) => ({
                    ...current,
                    scheduleMinutes: event.target.value,
                  }))
                }
              />
            </label>

            <label>
              Max requests per run
              <input
                type="number"
                min="1"
                max="10000"
                value={automationForm.maxRequestsPerRun}
                onChange={(event) =>
                  setAutomationForm((current) => ({
                    ...current,
                    maxRequestsPerRun: event.target.value,
                  }))
                }
              />
            </label>
          </div>

          <div className="automation-meta">
            <span>Last run: {formatRunTime(automationSettings?.lastRunAtUtc)}</span>
            <span>Next run: {formatRunTime(automationSettings?.nextRunAtUtc)}</span>
          </div>
        </section>
      )}

      <section className="automation-panel">
        <div className="automation-head">
          <div>
            <h3>Scheduler status</h3>
            <p>Background worker health and queue summary.</p>
          </div>
          <button
            className="secondary"
            onClick={loadAutomationStatus}
            disabled={automationStatusLoading}
          >
            {automationStatusLoading ? 'Refreshing...' : 'Refresh'}
          </button>
        </div>

        {automationStatus ? (
          <div className="automation-meta">
            <span>Now (UTC): {formatRunTime(automationStatus.nowUtc)}</span>
            <span>Enabled projects: {automationStatus.enabledProjects ?? 0}</span>
            <span>Due projects: {automationStatus.dueProjects ?? 0}</span>
            <span>Active jobs: {automationStatus.activeJobs ?? 0}</span>
            <span>Last tick: {formatRunTime(automationStatus.scheduler?.lastTickUtc)}</span>
            <span>Last queued: {automationStatus.scheduler?.lastQueuedJobs ?? 0}</span>
            <span>Last due: {automationStatus.scheduler?.lastDueProjects ?? 0}</span>
            <span>Last error: {automationStatus.scheduler?.lastError || 'None'}</span>
          </div>
        ) : (
          <p className="status">Scheduler status unavailable.</p>
        )}
      </section>

      {loading && <p className="status">Loading...</p>}
      {saving && <p className="status">Saving changes...</p>}
      {autoFilling && <p className="status">Auto-filling missing translations...</p>}
      {pollingJob && activeJob?.jobId && (
        <div className="status" style={{ display: 'flex', alignItems: 'center', gap: '0.5rem' }}>
          <span>
            Auto-translate job {String(activeJob.jobId).slice(0, 8)} in progress: {activeJob.processedChunks ?? 0}/
            {activeJob.totalChunks ?? 0} chunks ({activeJob.progressPercent ?? 0}%)
          </span>
          <button
            className="secondary"
            onClick={() => {
              void cancelActiveTranslationJob()
            }}
            disabled={cancelingJob}
          >
            {cancelingJob ? 'Canceling...' : 'Cancel Job'}
          </button>
        </div>
      )}
      {!pollingJob && activeJob?.jobId && String(activeJob.status || '').toLowerCase() === 'completed' && (
        <p className="status">
          Last auto-translate job {String(activeJob.jobId).slice(0, 8)} completed.
        </p>
      )}
      {!pollingJob && activeJob?.jobId && String(activeJob.status || '').toLowerCase() === 'canceled' && (
        <p className="status">
          Last auto-translate job {String(activeJob.jobId).slice(0, 8)} was canceled.
        </p>
      )}
      {!pollingJob && activeJob?.failedChunks?.length > 0 && (
        <p className="status">
          {activeJob.failedChunks.length} batch(es) failed in the last job.{' '}
          <button className="secondary" onClick={retryFailedTranslations} disabled={retryingJob}>
            {retryingJob ? 'Retrying...' : 'Retry failed'}
          </button>
        </p>
      )}
      {error && <p className="error">{error}</p>}
      {toast && <p className="toast">{toast}</p>}

      {!loading && selectedProjectId && (
        <section className="coverage-panel">
          <div className="coverage-summary">
            <h3>Coverage</h3>
            {coverageLoading ? (
              <p>Loading coverage...</p>
            ) : coverageStats ? (
              <>
                <p>
                  Base language: <strong>{coverageStats.baseLanguageCode}</strong> with{' '}
                  <strong>{coverageStats.totalBaseKeys}</strong> keys
                </p>
                {coverageStats.outdatedUnknownOrigin > 0 && (
                  <p>
                    <strong>{coverageStats.outdatedUnknownOrigin}</strong> outdated translation(s) are kept because
                    their author is unknown.{' '}
                    <button className="secondary" onClick={retranslateOutdated} disabled={autoFilling || pollingJob}>
                      Re-translate them
                    </button>
                  </p>
                )}
                <div className="free-tier-panel">
                  <div className="free-tier-head">
                    <h4>Free tier usage</h4>
                    <span>
                      {usageLoading || !usageStats
                        ? 'loading...'
                        : `${requestUsagePercent}% of request budget used`}
                    </span>
                  </div>

                  <div className="usage-block">
                    <div className="usage-line">
                      <span>Requests per minute</span>
                      <span>
                        {usageLoading || !usageStats
                          ? 'loading...'
                          : `${usageStats.currentRpmUsage}/${usageStats.rpmLimit} used (${rpmUsagePercent}%)`}
                      </span>
                    </div>
                    <div className="usage-bar" aria-hidden="true">
                      <div className="usage-fill usage-fill-rpm" style={{ width: `${rpmUsagePercent}%` }} />
                    </div>
                  </div>

                  <div className="usage-block">
                    <div className="usage-line">
                      <span>Tokens per minute</span>
                      <span>
                        {usageLoading || !usageStats
                          ? 'loading...'
                          : `${usageStats.currentTpmUsage}/${usageStats.tpmLimit} used (${tokenUsagePercent}%)`}
                      </span>
                    </div>
                    <div className="usage-bar" aria-hidden="true">
                      <div className="usage-fill usage-fill-request" style={{ width: `${tokenUsagePercent}%` }} />
                    </div>
                  </div>

                  <div className="usage-block">
                    <div className="usage-line">
                      <span>Requests per day</span>
                      <span>
                        {usageLoading || !usageStats
                          ? 'loading...'
                          : `${usageStats.currentRpdUsage}/${usageStats.rpdLimit} used (${requestUsagePercent}%)`}
                      </span>
                    </div>
                    <div className="usage-bar" aria-hidden="true">
                      <div className="usage-fill usage-fill-request" style={{ width: `${requestUsagePercent}%` }} />
                    </div>
                  </div>

                  <p className="free-tier-note">
                    Guardrails: keep calls under 5 RPM, stay within 250K TPM, and stay under 20 requests per day.
                  </p>
                </div>
              </>
            ) : (
              <p>Coverage data is unavailable right now.</p>
            )}
          </div>

          {!coverageLoading && coverageStats?.languages?.length > 0 && (
            <div className="coverage-grid">
              {coverageStats.languages.map((item) => (
                <article
                  key={item.languageCode}
                  className={
                    item.languageCode === coverageStats.baseLanguageCode
                      ? 'coverage-item coverage-item-base'
                      : 'coverage-item'
                  }
                >
                  <div className="coverage-item-head">
                    <strong>{item.languageCode}</strong>
                    <span>{item.completionPercent}%</span>
                  </div>
                  <p>
                    Missing: <strong>{item.missingKeys}</strong>
                  </p>
                  {item.outdatedKeys > 0 && (
                    <p>
                      Outdated: <strong>{item.outdatedKeys}</strong>
                    </p>
                  )}
                </article>
              ))}
            </div>
          )}
        </section>
      )}

      {!loading && (
        <TranslationTable
          rows={visibleRows}
          languages={tableLanguages}
          onSaveCell={upsertTranslation}
          onDeleteKey={deleteKey}
          onEditNote={editNote}
          emptyStateMessage={
            showOnlyMissingRows
              ? 'No rows with missing translations match the current filters.'
              : 'No translation keys found for this project.'
          }
        />
      )}

      {!loading && totalKeys > 0 && (
        <section className="pagination-bar">
          <p>
            Page {currentPage} of {totalPages} ({totalKeys} keys)
          </p>
          <div className="pagination-actions">
            <button
              className="secondary"
              onClick={() => setCurrentPage(1)}
              disabled={currentPage === 1}
            >
              First
            </button>
            <button
              className="secondary"
              onClick={() => setCurrentPage((page) => Math.max(1, page - 1))}
              disabled={currentPage === 1}
            >
              Previous
            </button>
            <button
              className="secondary"
              onClick={() => setCurrentPage((page) => Math.min(totalPages, page + 1))}
              disabled={currentPage >= totalPages}
            >
              Next
            </button>
            <button
              className="secondary"
              onClick={() => setCurrentPage(totalPages)}
              disabled={currentPage >= totalPages}
            >
              Last
            </button>
          </div>
        </section>
      )}

      <AddKeyModal
        isOpen={showAddModal}
        defaultLanguageCode={selectedProject?.defaultLanguageCode ?? 'en'}
        onClose={() => setShowAddModal(false)}
        onCreate={createKey}
      />

      <ImportLanguageModal
        isOpen={showImportModal}
        languages={availableLanguages}
        defaultLanguageCode={selectedProject?.defaultLanguageCode ?? 'en'}
        onClose={() => setShowImportModal(false)}
        onImport={importFlatJson}
      />

      <CreateLanguageModal
        isOpen={showCreateLanguageModal}
        defaultLanguageCode={selectedProject?.defaultLanguageCode ?? 'en'}
        onClose={() => setShowCreateLanguageModal(false)}
        onCreate={createLanguage}
      />

      <ExportJsonModal
        isOpen={showExportModal}
        languages={languages}
        defaultLanguageCode={selectedProject?.defaultLanguageCode ?? 'en'}
        isSubmitting={exporting}
        onClose={() => setShowExportModal(false)}
        onExport={exportFlatJson}
      />

      <AutoFillMissingModal
        isOpen={showAutoFillModal}
        languages={availableLanguages}
        defaultLanguageCode={selectedProject?.defaultLanguageCode ?? 'en'}
        isSubmitting={autoFilling}
        onClose={() => setShowAutoFillModal(false)}
        onAutoFill={autoFillMissingTranslations}
        onQuotaExceeded={(requestError) => {
          const responseStatus = requestError?.response?.status
          const serverMessage =
            requestError?.response?.data?.message ||
            requestError?.response?.data?.action ||
            requestError?.response?.data?.detail ||
            'The free quota was reached for this translation request.'

          const normalizedMessage = String(serverMessage).toLowerCase()
          const isProviderHighDemand =
            responseStatus === 503 ||
            normalizedMessage.includes('currently experiencing high demand') ||
            normalizedMessage.includes('"status": "unavailable"') ||
            normalizedMessage.includes('status":"unavailable"')

          setQuotaModalMessage(
            isProviderHighDemand
              ? 'Translation service is currently experiencing high demand. Please try again later.'
              : String(serverMessage),
          )
          setQuotaModalMode(isProviderHighDemand ? 'high-demand' : 'quota')
          setShowQuotaModal(true)
        }}
      />

      {showAttentionModal && (
        <NeedsAttentionModal
          projectId={selectedProjectId}
          languages={targetLanguageOptions}
          onClose={() => {
            setShowAttentionModal(false)
            void reloadView()
          }}
          onSave={upsertTranslation}
          onRetranslate={(items) =>
            queueTranslationJob(
              Object.fromEntries(items.map((item) => [item.key, item.source])),
              Array.from(new Set(items.map((item) => item.languageCode))),
            )
          }
        />
      )}

      {showCreateProjectModal && (
        <CreateProjectModal
          projects={projects}
          selectedProjectId={selectedProjectId}
          onClose={() => setShowCreateProjectModal(false)}
          onCreate={createProject}
        />
      )}

      {showSyncLanguagesModal && (
        <SyncLanguagesModal
          project={selectedProject}
          onClose={() => setShowSyncLanguagesModal(false)}
          onSynced={(count) => {
            setToast(`Added the languages of ${selectedProject.name} to ${count} project(s).`)
            clearToastSoon()
          }}
        />
      )}

      {showGlossaryModal && (
        <GlossaryModal
          projectId={selectedProjectId}
          languages={targetLanguageOptions}
          onClose={() => setShowGlossaryModal(false)}
        />
      )}

      {showClaudeTranslateModal && (
        <ClaudeTranslateModal
          projectId={selectedProjectId}
          languages={targetLanguageOptions}
          onClose={() => setShowClaudeTranslateModal(false)}
          onChanged={async (toastMessage) => {
            if (toastMessage) {
              setToast(toastMessage)
              clearToastSoon()
            }
            await reloadView()
          }}
        />
      )}

      {showReviewModal && (
        <ClaudeReviewModal
          projectId={selectedProjectId}
          languages={targetLanguageOptions}
          onClose={() => setShowReviewModal(false)}
          onApplied={async (outcome) => {
            const replaced = outcome.items.filter((item) => item.action === 'replace').length
            setToast(`Claude review applied: ${outcome.approved} approved, ${replaced} replaced.`)
            clearToastSoon()
            await reloadView()
          }}
        />
      )}

      {showHistoryModal && (
        <HistoryModal
          projectId={selectedProjectId}
          onClose={() => setShowHistoryModal(false)}
          onUndone={handleUndone}
        />
      )}

      <TranslationQuotaModal
        isOpen={showQuotaModal}
        mode={quotaModalMode}
        message={quotaModalMessage}
        onClose={() => setShowQuotaModal(false)}
        onOpenExport={() => {
          setShowQuotaModal(false)
          setShowAutoFillModal(false)
          setShowExportModal(true)
        }}
      />
    </div>
  )
}

export default TranslationsPage

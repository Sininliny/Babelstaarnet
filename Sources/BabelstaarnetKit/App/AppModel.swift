import AppKit
import BabelCore
import BabelNews
import BabelOCR
import BabelSpeech
import BabelTranslate
import Combine
import LanguageDanish
import LanguagePacks
import OSLog
import Translation
import UniformTypeIdentifiers
import UserNotifications

@MainActor
public final class AppModel: ObservableObject {
    public lazy var news: NewsService = {
        let service = NewsService(directory: LanguagePackageManager.profileURL(source: languages.source.code, target: languages.target.code))
        service.readingLanguageSupported = languages.source.code == "da"
        return service
    }()
    let languagePackages = LanguagePackageManager()
    lazy var newsTranslator = NewsTranslationQueue(languages: languages)
    private var argosEngineReady = false
    @Published public private(set) var newsWindowRequest = 0
    @Published public private(set) var wordBookWindowRequest = 0
    private lazy var newsPopup = NewsPopupController(news: news, translator: newsTranslator, openBook: { [weak self] in self?.openNewsBook() })
    public func openWordBook() { news.setBookPage(0); wordBookWindowRequest += 1 }
    public func openNewsBook() { news.setBookPage(1); newsWindowRequest += 1 }
    private let newsNotifications = NewsNotificationDelegate()
    @Published var supportedReading = UserDefaults.standard.bool(forKey: "reading.supported") {
        didSet { UserDefaults.standard.set(supportedReading, forKey: "reading.supported"); overlayController.supportedReading = supportedReading }
    }
    @Published var phase: ScanPhase = .idle
    @Published var pendingRegions: [TextRegion] = []
    @Published var ocrEngineName = "Detecting"
    @Published var translationEngineName = "Detecting"
    @Published var wordBridgeEngineReady = false
    @Published var engineSetupMessage = "Checking local engines"
    @Published var openSourceEnginesReady = false
    @Published var isInstallingEngines = false
    @Published var engineInstallationProgress: EngineInstallationProgress?
    @Published var engineInstallationError: String?
    @Published var contextualInstallationProgress: EngineInstallationProgress?
    @Published var contextualInstallationError: String?
    @Published var translationConfiguration: TranslationSession.Configuration
    @Published public var learningModeActive = false
    @Published private(set) var learnerTrackedWordCount = 0
    @Published private(set) var learnerFamiliarWordCount = 0
    @Published private(set) var learnerDataMessage: String?
    @Published private(set) var shortcutMessage: String?
    @Published public private(set) var detectionSuspendedForIdle = false
    @Published var screenPermissionGranted = false
    @Published var screenPermissionWasRequested: Bool
    @Published var liveMode = true {
        didSet {
            UserDefaults.standard.set(liveMode, forKey: Keys.liveMode)
            updateLiveMode()
        }
    }
    @Published var powerSavingEnabled = true {
        didSet {
            UserDefaults.standard.set(
                powerSavingEnabled,
                forKey: Keys.powerSavingEnabled
            )
            if !powerSavingEnabled {
                resumeDetectionFromIdle()
            }
            updateLiveMode()
        }
    }
    @Published var autoSpeak = true {
        didSet {
            UserDefaults.standard.set(autoSpeak, forKey: Keys.autoSpeak)
            refreshOverlayPreferences()
        }
    }
    @Published var hoverDelay = 0.45 {
        didSet {
            UserDefaults.standard.set(hoverDelay, forKey: Keys.hoverDelay)
            refreshOverlayPreferences()
        }
    }
    /// Whether an installed contextual glosser is used. Off, reading goes back
    /// to word-at-a-time translation and the model's memory is released.
    @Published var contextualGlossesEnabled = true {
        didSet {
            UserDefaults.standard.set(
                contextualGlossesEnabled,
                forKey: Keys.contextualGlossesEnabled
            )
            if !contextualGlossesEnabled {
                contextualGlossCoordinator.cancelWaiting()
                Task {
                    await contextualGlossService.shutdown()
                }
            }
        }
    }
    @Published private(set) var contextualGlossesInstalled = false
    @Published private(set) var contextualGlossStatus = "Not installed"
    @Published private(set) var isInstallingContextualGlosses = false
    @Published private(set) var hotKeyConfiguration =
        HotKeyConfiguration.defaults
    @Published private(set) var bridgeConfiguration =
        LearningBridgeConfiguration.both
    /// The voice a hovered word is spoken with. Settings says which one it is,
    /// and says so plainly when it is only the compact voice every Mac ships
    /// with, because a better one is a free download the reader would not
    /// otherwise know to look for.
    @Published private(set) var speechVoice: SpeechVoiceCandidate?

    /// The one place a language is named. Everything below is handed this
    /// pair rather than reaching for Danish itself, so a second language is a
    /// second pack and this line.
    let languages = LanguagePair.configured(source: LanguagePackageManager.selection.source, target: LanguagePackageManager.selection.target)
    private var pairSuffix: String { languages.source.code == "da" && languages.target.code == "en" ? "" : "." + languages.source.code + "--" + languages.target.code }

    private let captureService = ScreenCaptureService()
    private lazy var ocrService = OCRService(language: languages.source)
    private lazy var argosTranslationService = ArgosTranslationService(
        languages: languages
    )
    private lazy var wordBridgeTranslationService = ArgosTranslationService(
        languages: languages
    )
    private lazy var beginnerGlossService = BeginnerGlossService(
        language: languages.source
    )
    private lazy var adaptiveWordBridgeService =
        AdaptiveSentenceBridgeService(language: languages.source)
    private lazy var translationQualityService = TranslationQualityService(
        language: languages.source
    )
    private lazy var contextualGlossService = ContextualGlossService(
        language: languages.source
    )
    private lazy var contextualGlossCoordinator = ContextualGlossCoordinator(
        service: contextualGlossService,
        languages: languages,
        onFailure: { [weak self] error in
            self?.contextualGlossStatus =
                "Stopped: \(error.localizedDescription)"
        }
    )
    private lazy var sentenceAssemblyPolicy = SentenceAssemblyPolicy(
        language: languages.source
    )
    private lazy var focusedRegionSelectionPolicy =
        FocusedRegionSelectionPolicy(language: languages.source)
    private lazy var learnerProfileStore: LearnerProfileStore = {
        let store = LearnerProfileStore(
            language: self.languages.source, storageKey: "learnerProfile.words" + self.pairSuffix
        )
        // The learner model decides what stays in Danish (docs/PROFILE_SYNC.md,
        // "Learning loop"). If its folder cannot be opened the Level rules stay.
        let base = LanguagePackageManager.profileURL(source: self.languages.source.code, target: self.languages.target.code)
        let structural = self.languages.source.structuralWords
        let local = base.appendingPathComponent("learning-device")
        if let profile = try? LearningProfile.open(
            sharedRoot: base.appendingPathComponent("learning-profile"), localState: local,
            deviceName: "Mac", now: LearningTime(Date()), structural: { structural.contains($0) }
        ) {
            store.attachLearning(profile, marker: local.appendingPathComponent("legacy-imported"))
        }
        return store
    }()
    private let systemIdleMonitor = SystemIdleMonitor()
    private let engineInstallerService = EngineInstallerService()
    private let speechService = SpeechService()
    private let latencyClock = ContinuousClock()
    private let latencyLogger = Logger(
        subsystem: "dev.sinin.babelstaarnet",
        category: "PipelineLatency"
    )
    private lazy var overlayController = OverlayWindowController(
        languages: languages,
        learnerProfile: learnerProfileStore,
        onSpeakSourceWord: { [weak self] word in
            guard let self else {
                return
            }
            self.speechService.speak(
                word,
                language: self.languages.source.speechVoice
            )
        },
        onLearnerProfileChanged: { [weak self] masteryChanged in
            self?.refreshLearnerProfileSummary(
                recalculateFamiliar: masteryChanged
            )
        },
        onSaveWord: { [weak self] word, sentence in
            guard let self else {
                return
            }
            let key = self.learnerProfileStore.normalizedKey(
                for: word.sourceText
            )
            self.wordBook.save(
                key: key,
                word: word.sourceText.trimmingCharacters(
                    in: .whitespacesAndNewlines
                        .union(.punctuationCharacters)
                ),
                meaning: word.translatedText,
                sentence: sentence,
                lemma: self.learnerProfileStore.lemma(forKey: key)
            )
        }
    )
    /// The words the reader asked about, with what they meant. Opened from
    /// the menu bar.
    lazy var wordBook = WordBookStore(storageKey: "wordBook.entries" + pairSuffix)
    private var isFillingWordBookMeanings = false
    private var pendingSentenceHelp: (String, CheckedContinuation<String, Error>)?
    private lazy var hotKeyService = HotKeyService { [weak self] in
        Task {
            await self?.toggleLearningMode()
        }
    }
    private var liveTask: Task<Void, Never>?
    private var scanTask: Task<Void, Never>?
    private var activationWarmUpTask: Task<Void, Never>?
    private var contextualWarmUpTask: Task<Void, Never>?
    private var translationShutdownTask: Task<Void, Never>?
    private var activeScanOrigin: CGPoint?
    private var translatedRegions: [TextRegion] = []
    private var hasStarted = false
    private var activationObserver: NSObjectProtocol?
    private var terminationObserver: NSObjectProtocol?
    private var scanGeneration = UUID()
    private var pendingGeneration: UUID?
    private var estimatedTextHeight: CGFloat?
    private var lastCapturePoint: CGPoint?
    private var lastCaptureDate: Date?
    private var lastCompletedScanDate: Date?
    /// Scans that failed since the last one that did not. One failed capture
    /// or recognition used to end the session: the menu bar icon went back to
    /// inactive and hovering stopped answering, while the reader, who had
    /// switched reading on and never off, saw no reason it should have.
    private var consecutiveScanFailures = 0
    private static let scanFailuresBeforeStopping = 5
    private let translationCache = BoundedCache<String, String>(capacity: 4_096)
    private let beginnerExplanationCache = BoundedCache<String, String>(
        capacity: 2_048
    )
    private let wordBridgeTranslationCache = BoundedCache<String, String>(
        capacity: 4_096
    )

    public init() {
        translationConfiguration = TranslationSession.Configuration(
            source: Locale.Language(identifier: languages.source.code),
            target: Locale.Language(identifier: languages.target.code)
        )
        let defaults = UserDefaults.standard
        screenPermissionWasRequested = defaults.bool(
            forKey: Keys.screenPermissionWasRequested
        )
        autoSpeak = defaults.object(forKey: Keys.autoSpeak) as? Bool ?? true
        hoverDelay = defaults.object(forKey: Keys.hoverDelay) as? Double ?? 0.45
        contextualGlossesEnabled = defaults.object(
            forKey: Keys.contextualGlossesEnabled
        ) as? Bool ?? true
        liveMode = defaults.object(forKey: Keys.liveMode) as? Bool ?? true
        powerSavingEnabled = defaults.object(
            forKey: Keys.powerSavingEnabled
        ) as? Bool ?? true
        if let data = defaults.data(forKey: Keys.hotKeyConfiguration),
           let decoded = try? JSONDecoder().decode(
            HotKeyConfiguration.self,
            from: data
           ), decoded.isValid {
            hotKeyConfiguration = decoded
        }
        if let data = defaults.data(forKey: Keys.bridgeConfiguration),
           let decoded = try? JSONDecoder().decode(
            LearningBridgeConfiguration.self,
            from: data
           ) {
            bridgeConfiguration = decoded
        }
        Self.removeObsoleteLearningPreferences(from: defaults)
        refreshLearnerProfileSummary()
        adoptEarlierUnknownWords(defaults: defaults)

        Task { @MainActor [weak self] in
            self?.start()
        }
    }

    func refreshSpeechVoice() {
        speechVoice = speechService.installedVoice(
            for: languages.source.speechVoice
        )
    }

    func applyLanguages() {
        guard languagePackages.valid, !languagePackages.busy else { return }
        learnerProfileStore.flushPersistence(); wordBook.flushPersistence(); languagePackages.saveSelection(); relaunch()
    }
    func manageLanguagePackages(_ operation: String) async {
        guard !isInstallingEngines, !isInstallingContextualGlosses else { return }
        if operation != "status" {
            deactivateLearningMode()
            news.cancelGeneration()
            await argosTranslationService.shutdown(); await wordBridgeTranslationService.shutdown()
            await contextualGlossService.shutdown()
        }
        await languagePackages.manage(operation)
        if operation != "status" { await checkEngineReadiness() }
    }
    func start() {
        guard !hasStarted else {
            return
        }
        hasStarted = true
        overlayController.supportedReading = supportedReading
        overlayController.previousMeaning = { [weak self] key in self?.wordBook.entries.first(where: { $0.id == key })?.meaning }
        overlayController.learnedBefore = { [weak self] key in
            guard let self else { return false }
            return self.wordBook.entries.contains(where: { $0.id == key }) || self.learnerProfileStore.progress(forKey: key).knownConfirmationCount > 0
        }
        overlayController.translateSentence = { [weak self] text in
            guard let self else { throw CancellationError() }
            if self.openSourceEnginesReady { return try await self.argosTranslationService.translate([text]).first ?? "" }
            self.pendingSentenceHelp?.1.resume(throwing: CancellationError())
            return try await withCheckedThrowingContinuation { continuation in
                self.pendingSentenceHelp = (text, continuation)
                self.translationConfiguration.invalidate()
            }
        }
        if languages.source.code != "da" { news.configure(enabled: false, background: false, notify: false, topic: news.preferences.topic, hour: news.preferences.digestHour) }
        news.learningUnits = { [weak self] in
            guard let self else { return [] }
            let saved = self.wordBook.entries.filter { Date().timeIntervalSince($0.savedAt) <= 14 * 86400 }.map(\.word)
            return saved + self.learnerProfileStore.recentLearningUnits()
        }
        news.readingActive = { [weak self] in self?.learningModeActive == true && self?.detectionSuspendedForIdle != true }
        newsTranslator.local = { [weak self] texts in
            guard let self, self.argosEngineReady else { return nil }
            return try await self.argosTranslationService.translate(texts)
        }
        news.reader.translate = { [weak self] texts in
            guard let self else { throw CancellationError() }; return try await self.newsTranslator.translate(texts)
        }
        news.reader.cachedWordMeaning = { [weak self] word in
            guard let self else { return nil }
            let key = self.languages.source.normalized(word), folded = self.languages.source.folded(word)
            return self.wordBook.entries.first(where: { $0.id == key && !$0.meaning.isEmpty })?.meaning
                ?? self.languages.source.exactGlosses[key] ?? self.languages.source.closedClassGlosses[folded]
        }
        news.reader.knowledgeLevel = { [weak self] word in self?.learnerProfileStore.progress(for: word).effectiveKnowledgeLevel() ?? 0 }
        news.reader.wordBands = languages.source.newsWordBands
        news.reader.supportedReading = { [weak self] in self?.supportedReading ?? false }
        news.reader.contextualWords = { [weak self] text, words in
            guard let self, self.contextualGlossesEnabled, self.contextualGlossService.isInstalled,
                  !self.learningModeActive || self.detectionSuspendedForIdle else { throw URLError(.resourceUnavailable) }
            var values: [String: String] = [:]
            for start in stride(from: 0, to: words.count, by: 8) {
                let batch = Array(words[start..<min(start + 8, words.count)])
                let reply = try await self.contextualGlossService.glossPublicExcerpt(sentence: text, words: batch)
                try Task.checkCancellation()
                for (word, gloss) in zip(batch, reply.glosses) { values[word] = gloss }
            }
            return values
        }
        news.reader.speak = { [weak self] text in
            guard let self else { return }; self.speechService.speak(text, language: self.languages.source.speechVoice)
        }
        news.reader.saveWord = { [weak self] word, meaning, context in
            guard let self else { return }; let key = self.languages.source.normalized(word)
            self.wordBook.save(key: key, word: word, meaning: meaning, sentence: context)
        }

        news.meaningPreservationWords = languages.source.meaningPreservationWords
        news.languageInstructions = languages.source.newsSimplificationInstructions
        news.excludedLearningUnits = languages.source.structuralWords
        news.modelAvailable = { [weak self] in self?.contextualGlossService.isInstalled == true }
        news.modelIdentity = { [weak self] in self?.contextualGlossService.modelIdentity ?? "Local MLX" }
        news.simplifyExcerpt = { [weak self] text in
            guard let self else { throw CancellationError() }
            return try await self.contextualGlossService.simplifyPublicExcerpt(text)
        }
        news.deliverDigest = { [weak self] articles in
            let center = UNUserNotificationCenter.current()
            let settings = await center.notificationSettings()
            guard let self, self.news.preferences.enabled, self.news.preferences.notify, !self.learningModeActive, !self.news.pageVisible,
                  settings.authorizationStatus == .authorized, let first = articles.first else { return false }
            let content = UNMutableNotificationContent(); content.title = "DR · something new to read"; content.body = first.title
            content.interruptionLevel = .passive
            do { try await center.add(UNNotificationRequest(identifier: "Babelstaarnet.news.digest", content: content, trigger: nil)); return true } catch { return false }
        }
        news.popupAllowed = { [weak self] in self?.newsPopup.allowed == true }
        news.presentPopup = { [weak self] item in self?.newsPopup.present(item) == true }
        news.startBackground()
        newsNotifications.onOpen = { [weak self] in
            self?.openNewsBook()
        }
        UNUserNotificationCenter.current().delegate = newsNotifications
        screenPermissionGranted = captureService.hasPermission
        refreshSpeechVoice()
        hotKeyService.register(
            shortcut: hotKeyConfiguration.toggleLearning
        )
        activationObserver = NotificationCenter.default.addObserver(
            forName: NSApplication.didBecomeActiveNotification,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            Task { @MainActor in
                self?.refreshScreenPermission()
                // Coming back from System Settings is also how a newly
                // downloaded voice arrives.
                self?.refreshSpeechVoice()
            }
        }
        terminationObserver = NotificationCenter.default.addObserver(
            forName: NSApplication.willTerminateNotification,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated {
                self?.learnerProfileStore.flushPersistence()
                self?.wordBook.flushPersistence()
                self?.news.stop()
                self?.newsPopup.dismiss()
            }
        }
        Task {
            await checkEngineReadiness()
        }
        Task {
            await captureService.warmUp()
        }
    }

    func checkEngineReadiness() async {
        let keepTranslationWarm = bridgeConfiguration.hasVisibleBridge
        let keepWordBridgeWarm = bridgeConfiguration.showsWordBridge
        async let tesseractCheck = ocrService.isOpenSourceEngineReady()
        async let argosCheck = argosTranslationService.isReady(
            keepWarm: keepTranslationWarm
        )
        async let wordBridgeCheck = wordBridgeTranslationService
            .isWordBridgeReady(keepWarm: keepWordBridgeWarm)
        let (tesseractReady, argosReady, wordBridgeReady) = await (
            tesseractCheck,
            argosCheck,
            wordBridgeCheck
        )
        argosEngineReady = argosReady
        wordBridgeEngineReady = wordBridgeReady

        ocrEngineName = tesseractReady
            ? "Tesseract OCR — ready"
            : "Tesseract OCR — not installed"
        translationEngineName = argosReady
            ? "Argos Translate — ready"
            : "Argos Translate — not installed"
        openSourceEnginesReady = argosReady

        switch (tesseractReady, argosReady, wordBridgeReady) {
        case (true, true, true):
            engineSetupMessage = "All local learning engines are ready."
        case (false, false, _):
            engineSetupMessage = "Install Tesseract and Argos for the preferred local pipeline."
        case (false, true, _):
            engineSetupMessage =
                "Argos is ready; Tesseract \(languages.source.displayName) OCR is missing."
        case (true, false, _):
            engineSetupMessage =
                "Tesseract is ready; Argos \(languages.source.displayName) → \(languages.target.displayName) is missing."
        case (true, true, false):
            engineSetupMessage = "Install the local adaptive word-bridge resources."
        }
        contextualGlossCoordinator.resetFailure()
        refreshContextualGlossStatus()
    }

    /// Whether the contextual glosser is on disk, without starting it: the
    /// model is loaded when reading starts, not when the app does.
    private func refreshContextualGlossStatus() {
        contextualGlossesInstalled = contextualGlossService.isInstalled
        contextualGlossStatus = contextualGlossesInstalled
            ? "Installed — loads when reading starts"
            : "Not installed"
    }

    func installContextualGlosses() async {
        guard !isInstallingContextualGlosses, !isInstallingEngines, !languagePackages.busy else {
            return
        }
        isInstallingContextualGlosses = true
        defer { isInstallingContextualGlosses = false }
        contextualInstallationError = nil
        contextualInstallationProgress = EngineInstallationProgress(message: "Preparing the language model")
        contextualGlossStatus = "Downloading the language model"
        do {
            _ = try await engineInstallerService.installContextualGlosses { [weak self] progress in
                self?.contextualInstallationProgress = progress
            }
            await contextualGlossService.shutdown()
            contextualGlossCoordinator.resetFailure()
            refreshContextualGlossStatus()
            if contextualGlossesInstalled {
                contextualGlossStatus = "Starting the model"
                contextualInstallationProgress = EngineInstallationProgress(message: "Checking the language model")
                let ready = await contextualGlossService.isReady(
                    keepWarm: learningModeActive
                )
                contextualGlossStatus = ready
                    ? "Ready"
                    : "Installed, but the model did not start"
            }
        } catch {
            contextualInstallationError = error.localizedDescription
            contextualGlossStatus = "Installation failed — see details below."
        }
    }

    func installOpenSourceEngines() async {
        guard !isInstallingEngines, !isInstallingContextualGlosses, !languagePackages.busy else {
            return
        }
        if languages.source.code != "da" || languages.target.code != "en" {
            deactivateLearningMode(); news.cancelGeneration()
            await argosTranslationService.shutdown(); await wordBridgeTranslationService.shutdown(); await contextualGlossService.shutdown()
            await languagePackages.manage("install", sourceID: languages.source.code, targetID: languages.target.code)
            await checkEngineReadiness()
            return
        }

        isInstallingEngines = true
        defer { isInstallingEngines = false }
        engineInstallationError = nil
        engineInstallationProgress = EngineInstallationProgress(message: "Preparing local engines")
        engineSetupMessage = "Installing local engines and language models"
        do {
            // Updating a Python environment underneath a running worker can
            // leave it using old libraries or dictionary data.
            if learningModeActive { deactivateLearningMode() }
            await argosTranslationService.shutdown()
            await wordBridgeTranslationService.shutdown()
            await contextualGlossService.shutdown()
            _ = try await engineInstallerService.install { [weak self] progress in
                self?.engineInstallationProgress = progress
            }
            engineInstallationProgress = EngineInstallationProgress(
                message: "Checking installed engines", completedSteps: 8, totalSteps: 9
            )
            await checkEngineReadiness()
            if !openSourceEnginesReady {
                engineSetupMessage = "Installation finished, but an engine failed its readiness check."
                engineInstallationError = "\(ocrEngineName)\n\(translationEngineName)\nAdaptive word bridge: \(wordBridgeEngineReady ? "ready" : "not ready")"
            } else {
                engineInstallationProgress = EngineInstallationProgress(
                    message: "All local engines are ready", completedSteps: 9, totalSteps: 9
                )
            }
        } catch {
            engineSetupMessage = "Engine installation failed. Please retry after checking the details below."
            engineInstallationError = error.localizedDescription
        }
    }

    /// What stopped the last reading session, if something did.
    ///
    /// Every failure used to be written into `phase` and then never shown
    /// anywhere, so a session that ended because translation or capture failed
    /// looked exactly like one the reader had switched off: hovering simply
    /// stopped answering. The menu bar carries the reason now, and clears it as
    /// soon as reading resumes.
    var failureMessage: String? {
        guard case let .failed(message) = phase else {
            return nil
        }
        return message
    }

    func requestScreenPermission() {
        screenPermissionWasRequested = true
        UserDefaults.standard.set(
            true,
            forKey: Keys.screenPermissionWasRequested
        )
        screenPermissionGranted = captureService.requestPermission()
        if screenPermissionGranted {
            clearPermissionRequestState()
        } else {
            phase = .failed(
                message: "Allow Screen Recording, then relaunch Babelstårnet."
            )
        }
    }

    func beginGuidedSetup() {
        requestScreenPermission()
        if !screenPermissionGranted {
            openScreenRecordingSettings()
        }
    }

    func refreshScreenPermission() {
        screenPermissionGranted = captureService.hasPermission
        if screenPermissionGranted {
            clearPermissionRequestState()
        } else {
            deactivateLearningMode()
        }
    }

    func relaunch() {
        let configuration = NSWorkspace.OpenConfiguration()
        configuration.createsNewApplicationInstance = true
        NSWorkspace.shared.openApplication(
            at: Bundle.main.bundleURL,
            configuration: configuration
        ) { [weak self] _, error in
            Task { @MainActor in
                if let error {
                    self?.phase = .failed(
                        message: "Relaunch failed: \(error.localizedDescription)"
                    )
                    return
                }
                NSApplication.shared.terminate(nil)
            }
        }
    }

    func openScreenRecordingSettings() {
        guard let url = URL(
            string: "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture"
        ) else {
            return
        }
        NSWorkspace.shared.open(url)
    }

    var toggleLearningShortcutLabel: String {
        hotKeyConfiguration.toggleLearning.displayText
    }

    /// What a visible bubble responds to. The bubble stays silent about this
    /// while the learner reads, so the menu carries the discovery instead.
    var bubbleShortcutHints: [(key: String, label: String)] {
        [
            (hotKeyConfiguration.known.displayText, "Knew"),
            (hotKeyConfiguration.dontKnow.displayText, "Don’t know"),
            (hotKeyConfiguration.togglePin.displayText, "Pin")
        ]
    }

    @discardableResult
    func updateShortcut(
        _ shortcut: AppShortcut,
        for action: ConfigurableHotKeyAction
    ) -> Bool {
        guard shortcut.isValid else {
            shortcutMessage = "That key cannot be used as a shortcut."
            return false
        }
        if action.requiresModifier, shortcut.modifiers.isEmpty {
            shortcutMessage = "Toggle hover learning needs at least one modifier key."
            return false
        }
        if let conflict = hotKeyConfiguration.conflict(
            for: shortcut,
            excluding: action
        ) {
            shortcutMessage = "That shortcut is already used by \(conflict.title)."
            return false
        }
        hotKeyConfiguration.set(shortcut, for: action)
        shortcutMessage = nil
        saveHotKeyConfiguration()
        applyHotKeyConfiguration()
        return true
    }

    func updateHoldModifier(_ modifier: BubbleHoldModifier) {
        hotKeyConfiguration.holdModifier = modifier
        shortcutMessage = nil
        saveHotKeyConfiguration()
        applyHotKeyConfiguration()
    }

    func setWordBridgeEnabled(_ enabled: Bool) {
        bridgeConfiguration.showsWordBridge = enabled
        saveBridgeConfiguration()
        releaseUnusedTranslationWorkers()
        refreshOverlayPreferences()
    }

    func setSentenceBridgeEnabled(_ enabled: Bool) {
        bridgeConfiguration.showsSentenceBridge = enabled
        saveBridgeConfiguration()
        releaseUnusedTranslationWorkers()
        refreshOverlayPreferences()
    }

    func resetHotKeyConfiguration() {
        hotKeyConfiguration = .defaults
        shortcutMessage = "Shortcuts restored to defaults."
        saveHotKeyConfiguration()
        applyHotKeyConfiguration()
    }

    func resetLearnerProfile() {
        learnerProfileStore.reset()
        refreshLearnerProfileSummary()
        refreshOverlayPreferences()
    }

    func confirmAndResetLearnerProfile() {
        let alert = NSAlert()
        alert.messageText = "Reset the adaptive learning profile?"
        alert.informativeText = "This removes all locally stored word familiarity signals."
        alert.alertStyle = .warning
        alert.addButton(withTitle: "Reset Profile")
        alert.addButton(withTitle: "Cancel")
        guard alert.runModal() == .alertFirstButtonReturn else {
            return
        }
        resetLearnerProfile()
    }

    func exportLearnerProfile() {
        do {
            let data = try learnerProfileStore.exportData()
            let panel = NSSavePanel()
            panel.title = "Export Learning Profile"
            panel.prompt = "Export"
            panel.allowedContentTypes = [.json]
            panel.canCreateDirectories = true
            panel.nameFieldStringValue = "Babelstaarnet-Learning-Profile-\(Self.exportDateString()).json"
            guard panel.runModal() == .OK,
                  let url = panel.url else {
                return
            }
            let hasSecurityAccess = url.startAccessingSecurityScopedResource()
            defer {
                if hasSecurityAccess {
                    url.stopAccessingSecurityScopedResource()
                }
            }
            try data.write(to: url, options: .atomic)
            learnerDataMessage = "Exported \(Self.wordCountDescription(learnerTrackedWordCount)) to \(url.lastPathComponent)."
        } catch {
            showLearnerProfileError(
                title: "Couldn’t Export Learning Profile",
                error: error
            )
        }
    }

    func importLearnerProfile() {
        let panel = NSOpenPanel()
        panel.title = "Import Learning Profile"
        panel.prompt = "Import"
        panel.allowedContentTypes = [.json]
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.canChooseFiles = true
        guard panel.runModal() == .OK,
              let url = panel.url else {
            return
        }

        do {
            let hasSecurityAccess = url.startAccessingSecurityScopedResource()
            defer {
                if hasSecurityAccess {
                    url.stopAccessingSecurityScopedResource()
                }
            }
            let data = try Data(contentsOf: url)
            let summary = try learnerProfileStore.importArchiveData(data)
            refreshLearnerProfileSummary()
            refreshOverlayPreferences()
            learnerDataMessage = "Imported \(Self.recordCountDescription(summary.importedWordCount)). Your profile now has \(Self.wordCountDescription(summary.totalWordCount))."
        } catch {
            showLearnerProfileError(
                title: "Couldn’t Import Learning Profile",
                error: error
            )
        }
    }

    /// Puts the words marked "Don't know" before the word book existed into
    /// it, once, so a reader who had been marking words finds them there.
    private func adoptEarlierUnknownWords(defaults: UserDefaults) {
        guard !defaults.bool(forKey: Keys.wordBookAdoptedProfile + pairSuffix) else {
            return
        }
        wordBook.adopt(
            learnerProfileStore.wordsMarkedUnknown().map {
                (key: $0.word, word: $0.word, seenAt: $0.lastSeen)
            }
        )
        defaults.set(true, forKey: Keys.wordBookAdoptedProfile + pairSuffix)
    }

    /// How well the reader knows a word in the book now.
    func wordBookFamiliarity(for entry: WordBookEntry) -> LearnerFamiliarity {
        learnerProfileStore.progress(forKey: entry.id).level()
    }

    /// The words in the book whose time has come round again, longest
    /// waiting first.
    func dueWordBookEntries(at date: Date = Date()) -> [WordBookEntry] {
        wordBook.entries
            .map { entry in
                (
                    entry,
                    learnerProfileStore.reviewDue(forKey: entry.id, at: date) ?? WordReviewPolicy.dueDate(
                        for: learnerProfileStore.progress(
                            forKey: entry.id,
                            at: date
                        ),
                        savedAt: entry.savedAt,
                        at: date
                    )
                )
            }
            .filter { $0.1 <= date }
            .sorted { $0.1 < $1.1 }
            .map(\.0)
    }

    var wordBookDueCount: Int {
        dueWordBookEntries().count
    }

    /// When `entry` next comes up for review.
    func wordBookDueDate(for entry: WordBookEntry) -> Date {
        learnerProfileStore.reviewDue(forKey: entry.id) ?? WordReviewPolicy.dueDate(
            for: learnerProfileStore.progress(forKey: entry.id),
            savedAt: entry.savedAt
        )
    }

    func reviewWordBookEntry(_ entry: WordBookEntry, remembered: Bool) {
        learnerProfileStore.recordReview(
            for: entry.id,
            remembered: remembered
        )
        refreshLearnerProfileSummary()
        refreshOverlayPreferences()
        objectWillChange.send()
    }

    func speakWordBookEntry(_ entry: WordBookEntry) {
        speechService.speak(
            entry.word,
            language: languages.source.speechVoice
        )
    }

    func markWordBookEntryKnown(_ entry: WordBookEntry) {
        learnerProfileStore.recordKnown(for: entry.id)
        refreshLearnerProfileSummary()
        refreshOverlayPreferences()
        objectWillChange.send()
    }

    func removeWordBookEntry(_ entry: WordBookEntry) {
        wordBook.remove(entry.id)
    }

    /// Meanings for words saved without one — only those adopted from the
    /// profile, since a word saved from a bubble keeps the bubble's meaning —
    /// from the same local engine that translates the page.
    func fillMissingWordBookMeanings() async {
        guard !isFillingWordBookMeanings else {
            return
        }
        let missing = wordBook.entries.filter { $0.meaning.isEmpty }
        guard !missing.isEmpty else {
            return
        }
        isFillingWordBookMeanings = true
        defer { isFillingWordBookMeanings = false }
        if let translations = try? await translationsWithLocalRecovery(
            missing.map(\.word)
        ) {
            for (entry, meaning) in zip(missing, translations)
            where !translationQualityService.needsRetry(
                source: entry.word,
                translation: meaning
            ) {
                wordBook.setMeaning(meaning, for: entry.id)
            }
        }
        if !learningModeActive {
            scheduleTranslationWorkerShutdown()
        }
    }

    func exportWordBook() {
        let panel = NSSavePanel()
        panel.title = "Export Word Book"
        panel.prompt = "Export"
        panel.allowedContentTypes = [.commaSeparatedText]
        panel.canCreateDirectories = true
        panel.nameFieldStringValue =
            "Babelstaarnet-Word-Book-\(Self.exportDateString()).csv"
        NSApp.activate(ignoringOtherApps: true)
        guard panel.runModal() == .OK, let url = panel.url else {
            return
        }
        do {
            try Data(wordBook.csv().utf8).write(to: url, options: .atomic)
        } catch {
            showLearnerProfileError(
                title: "Couldn’t Export Word Book",
                error: error
            )
        }
    }

    func toggleLearningMode() async {
        if learningModeActive || phase.isWorking {
            deactivateLearningMode()
            return
        }

        screenPermissionGranted = captureService.hasPermission
        guard screenPermissionGranted else {
            requestScreenPermission()
            return
        }

        learningModeActive = true
        overlayController.resetLearningSession()
        news.cancelGeneration()
        detectionSuspendedForIdle = false
        consecutiveScanFailures = 0
        contextualGlossCoordinator.resetFailure()
        translationShutdownTask?.cancel()
        translationShutdownTask = nil
        warmResourcesForActivation()
        scanGeneration = UUID()
        lastCapturePoint = nil
        lastCaptureDate = nil
        lastCompletedScanDate = nil
        requestScan(at: NSEvent.mouseLocation)
        updateLiveMode()
    }

    func deactivateLearningMode() {
        pendingSentenceHelp?.1.resume(throwing: CancellationError())
        pendingSentenceHelp = nil
        learningModeActive = false
        detectionSuspendedForIdle = false
        scanGeneration = UUID()
        pendingGeneration = nil
        pendingRegions = []
        // The page that was being read stops being an answer the moment reading
        // stops. Left behind, it was still the thing the next session opened
        // against: the menu bar reported a word count before anything had been
        // read, identifiers were carried over from whatever had been on screen
        // last time, and the whole page — text, translations, and bridges —
        // stayed resident while the app sat idle in the menu bar.
        translatedRegions = []
        overlayController.hide()
        speechService.stop()
        scanTask?.cancel()
        scanTask = nil
        activeScanOrigin = nil
        liveTask?.cancel()
        liveTask = nil
        lastCapturePoint = nil
        lastCaptureDate = nil
        lastCompletedScanDate = nil
        phase = .idle
        contextualGlossCoordinator.cancelWaiting()
        learnerProfileStore.flushPersistence()
        scheduleTranslationWorkerShutdown()
    }

    func translatePendingRegions(using session: TranslationSession) async {
        if let pending = pendingSentenceHelp {
            pendingSentenceHelp = nil
            do {
                guard await LanguageAvailability().status(from: Locale.Language(identifier: languages.source.code), to: Locale.Language(identifier: languages.target.code)) == .installed else { throw ArgosTranslationError.unavailable }
                let result = try await session.translate(pending.0); pending.1.resume(returning: result.targetText)
            }
            catch { pending.1.resume(throwing: error) }
            return
        }
        let snapshot = pendingRegions
        guard !snapshot.isEmpty,
              let generation = pendingGeneration,
              generation == scanGeneration,
              learningModeActive,
              phase == .translating else {
            return
        }

        do {
            // Reading never asks Apple to download a missing pair. Setup is
            // explicit in Languages & packs, including script-only pairs.
            guard await LanguageAvailability().status(from: Locale.Language(identifier: languages.source.code), to: Locale.Language(identifier: languages.target.code)) == .installed else { throw ArgosTranslationError.unavailable }
            let requests = translationRequests(for: snapshot)
            let responses = try await session.translations(from: requests)
            await apply(
                responses: responses,
                to: snapshot,
                generation: generation
            )
        } catch is CancellationError {
            return
        } catch {
            guard generation == scanGeneration else {
                return
            }
            stopAfterFailure(
                "Translation failed: \(error.localizedDescription)"
            )
        }
    }

    /// Ends a reading session that cannot continue, and records why.
    ///
    /// Stopping and explaining are the same event, so they happen in one place.
    /// Separately, a failure used to leave the app half-running: learning mode
    /// was off, but the hover overlay kept tracking the pointer and answering
    /// from the last regions it had, so the bubbles went on showing
    /// translations for a session that had already ended.
    private func stopAfterFailure(_ message: String) {
        deactivateLearningMode()
        phase = .failed(message: message)
    }

    /// Nothing readable was under the pointer. That is an ordinary outcome of
    /// moving across a page, not a failure, so the overlay is emptied and
    /// reading continues.
    private func presentNoReadableText() {
        translatedRegions = []
        lastCompletedScanDate = Date()
        consecutiveScanFailures = 0
        overlayController.show(
            regions: [],
            autoSpeak: autoSpeak,
            hoverDelay: hoverDelay,
            hotKeyConfiguration: hotKeyConfiguration,
            bridgeConfiguration: bridgeConfiguration
        )
        phase = .showing(regionCount: 0)
        if liveMode, liveTask == nil {
            updateLiveMode()
        }
    }

    private func requestScan(at cursor: CGPoint) {
        scanTask?.cancel()
        let generation = UUID()
        scanGeneration = generation
        activeScanOrigin = cursor
        phase = translatedRegions.isEmpty
            ? .idle
            : .showing(regionCount: wordCount(in: translatedRegions))

        scanTask = Task { [weak self] in
            guard let self else {
                return
            }
            await self.scanScreen(
                generation: generation,
                cursor: cursor
            )
            guard generation == self.scanGeneration else {
                return
            }
            self.scanTask = nil
            if self.phase == .translating,
               self.pendingGeneration == generation {
                return
            }
            self.activeScanOrigin = nil
        }
    }

    private func scanScreen(
        generation: UUID,
        cursor: CGPoint
    ) async {
        guard !phase.isWorking,
              learningModeActive,
              generation == scanGeneration else {
            return
        }

        screenPermissionGranted = captureService.hasPermission
        guard screenPermissionGranted else {
            deactivateLearningMode()
            requestScreenPermission()
            return
        }

        do {
            let scanStartedAt = latencyClock.now
            let now = Date()
            let velocity = cursorVelocity(at: cursor, now: now)
            lastCapturePoint = cursor
            lastCaptureDate = now

            phase = .capturing
            let captureStartedAt = latencyClock.now
            var capture = try await captureService.captureRegion(
                around: cursor,
                estimatedTextHeight: estimatedTextHeight,
                velocity: velocity
            )
            logLatency("capture", since: captureStartedAt)
            guard learningModeActive, generation == scanGeneration else {
                return
            }
            phase = .recognizing

            let recognitionStartedAt = latencyClock.now
            var result = try await ocrService.recognizeText(
                in: capture,
                focusPoint: cursor
            )
            ocrEngineName = result.engine

            if AdaptiveCapturePlanner.shouldExpand(
                regions: result.regions,
                captureFrame: capture.frame
            ) {
                let expandedCapture = try await captureService.captureRegion(
                    around: cursor,
                    estimatedTextHeight: estimatedTextHeight,
                    velocity: velocity,
                    expansion: 1.65
                )
                let expandedResult = try await ocrService.recognizeText(
                    in: expandedCapture,
                    focusPoint: cursor
                )
                if wordCount(in: expandedResult.regions)
                    >= wordCount(in: result.regions) {
                    capture = expandedCapture
                    result = expandedResult
                    ocrEngineName = expandedResult.engine
                }
            }
            logLatency("ocr", since: recognitionStartedAt)
            var allRegions = result.regions

            guard learningModeActive, generation == scanGeneration else {
                return
            }
            estimatedTextHeight = AdaptiveCapturePlanner.estimatedTextHeight(
                from: allRegions,
                previous: estimatedTextHeight
            )
            allRegions = focusedRegionSelectionPolicy.foregroundRegions(
                from: allRegions,
                at: cursor
            )
            allRegions = HoverHitTesting.stabilizeIdentifiers(
                in: allRegions,
                against: translatedRegions
            )
            guard !allRegions.isEmpty else {
                presentNoReadableText()
                return
            }

            let uniqueTexts = uniqueSourceTexts(in: allRegions)
            guard !uniqueTexts.isEmpty else {
                presentNoReadableText()
                return
            }

            if !bridgeConfiguration.hasVisibleBridge {
                apply(
                    translations: [:],
                    to: allRegions,
                    generation: generation
                )
                return
            }

            pendingRegions = allRegions
            pendingGeneration = generation
            phase = .translating

            await translateAndPresent(
                allRegions,
                uniqueTexts: uniqueTexts,
                cursor: cursor,
                generation: generation,
                scanStartedAt: scanStartedAt
            )
        } catch is CancellationError {
            return
        } catch {
            guard generation == scanGeneration else {
                return
            }
            consecutiveScanFailures += 1
            if case ScreenCaptureError.permissionDenied = error {
                stopAfterFailure(error.localizedDescription)
            } else if consecutiveScanFailures
                        >= Self.scanFailuresBeforeStopping {
                stopAfterFailure(error.localizedDescription)
            } else {
                // Left to the next poll, which scans again where the
                // pointer is then. The page already shown stays hoverable.
                phase = translatedRegions.isEmpty
                    ? .idle
                    : .showing(regionCount: wordCount(in: translatedRegions))
                pendingRegions = []
                pendingGeneration = nil
                lastCapturePoint = nil
                if liveMode, liveTask == nil {
                    updateLiveMode()
                }
            }
        }
    }

    /// Translates a page that has been read and shows it.
    ///
    /// Run once per scan, and once more for the same page if the contextual
    /// glosser answers about its sentence after the page was first shown: the
    /// page is shown straight away with word-at-a-time translations, and the
    /// translations the sentence gives replace them when they arrive. Every
    /// other answer on the page is served from a cache the first run filled,
    /// so the second run costs only the bubbles.
    private func translateAndPresent(
        _ allRegions: [TextRegion],
        uniqueTexts: [String],
        cursor: CGPoint,
        generation: UUID,
        scanStartedAt: ContinuousClock.Instant,
        answersVisibleWord: Bool = false
    ) async {
        let translationStartedAt = latencyClock.now
        let missingTexts = uniqueTexts.filter {
            translationCache[$0.lowercased()] == nil
        }
        if !missingTexts.isEmpty {
            // A failed batch leaves its words untranslated on this page
            // rather than holding the page back. It used to hand the scan
            // to Apple's translator, which has no Danish, so the session
            // stopped — or, if that never answered, sat in "translating"
            // with no bubble until the pointer moved a long way.
            let translations = (try? await translationsWithLocalRecovery(
                missingTexts
            )) ?? []
            guard !Task.isCancelled,
                  generation == scanGeneration else {
                return
            }
            for (source, translation) in zip(
                missingTexts,
                translations
            ) {
                if !translationQualityService.needsRetry(
                    source: source,
                    translation: translation
                ) {
                    translationCache[source.lowercased()] = translation
                }
            }
        }
        let contextual = contextualAnswer(
            for: allRegions,
            uniqueTexts: uniqueTexts,
            cursor: cursor,
            generation: generation,
            scanStartedAt: scanStartedAt
        )
        var translated: [String: String] = [:]
        var sourceTranslations: [String: String] = [:]
        translated.reserveCapacity(uniqueTexts.count)
        sourceTranslations.reserveCapacity(uniqueTexts.count)
        for text in uniqueTexts {
            let key = text.lowercased()
            // Two views of the same answer: what was translated, which
            // a word falls back to its own spelling for, and every
            // word paired with something to explain, which is that
            // spelling when nothing translated it. The sentence's own
            // gloss for a word wins over the one the word got alone.
            if let gloss = contextual?.glossesByWord[
                languages.source.normalized(text)
            ] {
                translated[key] = gloss
            } else if let translation = translationCache[key] {
                translated[key] = translation
            }
            sourceTranslations[key] = translated[key] ?? text
        }
        let focusedSourceKeys = focusedRegionSelectionPolicy
            .focusedSourceKeys(in: allRegions, at: cursor)
        let focusedTranslations = focusedSourceKeys.isEmpty
            ? sourceTranslations
            : sourceTranslations.filter {
                focusedSourceKeys.contains($0.key)
            }
        var explanations = bridgeConfiguration.showsWordBridge
            ? await beginnerExplanations(for: focusedTranslations)
            : [:]
        guard !Task.isCancelled,
              generation == scanGeneration else {
            return
        }
        if let contextual, let lemma = contextual.lemma {
            learnerProfileStore.recordLemma(lemma, forForm: contextual.focusKey)
        }
        if bridgeConfiguration.showsWordBridge,
           let contextual,
           let explanation = contextual.explanation {
            for key in focusedTranslations.keys
            where languages.source.normalized(key) == contextual.focusKey {
                explanations[key] = explanation
            }
        }
        let wordBridges = bridgeConfiguration.showsWordBridge
            ? await adaptiveWordBridges(from: explanations)
            : [:]
        guard !Task.isCancelled,
              generation == scanGeneration else {
            return
        }
        logLatency("bridges", since: translationStartedAt)
        logLatency("total", since: scanStartedAt)
        translationEngineName = contextual == nil
            ? "Argos Translate"
            : "Argos Translate, with contextual glosses"
        apply(
            translations: translated,
            explanations: explanations,
            wordBridges: wordBridges,
            to: allRegions,
            generation: generation,
            answersVisibleWord: answersVisibleWord
        )
    }

    /// What the contextual glosser has said about the sentence under the
    /// pointer, if it has answered already.
    ///
    /// When it has not, it is asked, and the page is translated again when it
    /// answers — provided nothing newer has been read in the meantime. A page
    /// that has been replaced by the time its answer arrives is not shown
    /// again; the answer is kept, and serves the next page that reads the
    /// same sentence.
    private func contextualAnswer(
        for regions: [TextRegion],
        uniqueTexts: [String],
        cursor: CGPoint,
        generation: UUID,
        scanStartedAt: ContinuousClock.Instant
    ) -> ContextualGlossAnswer? {
        guard contextualGlossesEnabled,
              bridgeConfiguration.hasVisibleBridge,
              let focused = focusedRegionSelectionPolicy.focusedWord(
                in: regions,
                at: cursor
              ),
              let request = ContextualGlossRequest(
                containing: focused.word,
                in: focused.region,
                among: regions,
                language: languages.source,
                assembly: sentenceAssemblyPolicy
              ) else {
            return nil
        }
        if let answer = contextualGlossCoordinator.cachedAnswer(for: request) {
            return answer
        }
        let askedAt = latencyClock.now
        contextualGlossCoordinator.ask(request) { [weak self] in
            guard let self,
                  self.learningModeActive,
                  generation == self.scanGeneration else {
                return
            }
            self.logLatency("contextual", since: askedAt)
            Task {
                await self.translateAndPresent(
                    regions,
                    uniqueTexts: uniqueTexts,
                    cursor: cursor,
                    generation: generation,
                    scanStartedAt: scanStartedAt,
                    answersVisibleWord: true
                )
            }
        }
        return nil
    }

    private func translationRequests(
        for regions: [TextRegion]
    ) -> [TranslationSession.Request] {
        uniqueSourceTexts(in: regions)
            .enumerated()
            .map { index, text in
                TranslationSession.Request(
                    sourceText: text,
                    clientIdentifier: "source:\(index)"
                )
            }
    }

    /// Every distinct word on the page, in reading order, one per spelling.
    ///
    /// What a word translates to depends on the word, never on which of its
    /// occurrences this is, so the page is addressed by spelling throughout.
    /// Keying the same answer once per occurrence instead meant formatting a
    /// UUID into a string for every word on screen, twice — once to record the
    /// translation and once to read it back — for a table that could only ever
    /// hold the same value under every key naming the same word.
    private func uniqueSourceTexts(
        in regions: [TextRegion]
    ) -> [String] {
        var seen = Set<String>()
        var texts: [String] = []
        for region in regions {
            for word in region.words
            where seen.insert(word.sourceText.lowercased()).inserted {
                texts.append(word.sourceText)
            }
        }
        return texts
    }

    private func apply(
        responses: [TranslationSession.Response],
        to regions: [TextRegion],
        generation: UUID
    ) async {
        let bySourceText = Dictionary(
            uniqueKeysWithValues: responses.map {
                (
                    $0.sourceText.lowercased(),
                    translationQualityService.bestTranslation(
                        source: $0.sourceText,
                        primary: $0.targetText
                    )
                )
            }
        )
        for (source, translation) in bySourceText {
            if !translationQualityService.needsRetry(
                source: source,
                translation: translation
            ) {
                translationCache[source] = translation
            }
        }
        let explanations = bridgeConfiguration.showsWordBridge
            ? await beginnerExplanations(for: bySourceText)
            : [:]
        let wordBridges = bridgeConfiguration.showsWordBridge
            ? await adaptiveWordBridges(from: explanations)
            : [:]
        apply(
            translations: bySourceText,
            explanations: explanations,
            wordBridges: wordBridges,
            to: regions,
            generation: generation
        )
    }

    /// Writes the page the reader will hover, keyed throughout by the word
    /// itself rather than by the occurrence.
    private func apply(
        translations: [String: String],
        explanations: [String: String] = [:],
        wordBridges: [String: AdaptiveSentenceBridge] = [:],
        to regions: [TextRegion],
        generation: UUID,
        answersVisibleWord: Bool = false
    ) {
        guard learningModeActive, generation == scanGeneration else {
            return
        }

        // A page repeats its words, and each repetition was re-reading the same
        // explanation for the same word: tokenizing it, deciding which of its
        // words need English, and looking each of those up again. This is main
        // actor work standing between a finished scan and the bubble, so it is
        // done once per distinct word instead of once per occurrence of one.
        var bridgeTranslationsBySourceKey: [String: [String: String]] = [:]
        translatedRegions = regions.map { region in
            var translatedRegion = region
            translatedRegion.words = region.words.map { word in
                var translatedWord = word
                let sourceKey = word.sourceText.lowercased()
                let explanation = explanations[sourceKey] ?? ""
                let bridge = wordBridges[sourceKey]
                translatedWord.translatedText = translations[sourceKey]
                    ?? word.sourceText
                translatedWord.wordBridgeText = bridge?.text ?? explanation
                translatedWord.wordBridgeEnglishTokenIndexes = bridge?
                    .englishTokenIndexes ?? []
                translatedWord.wordBridgeDanishText = explanation
                if let known = bridgeTranslationsBySourceKey[sourceKey] {
                    translatedWord.wordBridgeTranslations = known
                } else {
                    let resolved = Dictionary(
                        uniqueKeysWithValues: adaptiveWordBridgeService
                            .wordsNeedingEnglish(
                                in: explanation,
                                stateForWord: { _ in .unknown }
                            )
                            .compactMap { term in
                                wordBridgeTranslationCache[term].map {
                                    (term, $0)
                                }
                            }
                    )
                    bridgeTranslationsBySourceKey[sourceKey] = resolved
                    translatedWord.wordBridgeTranslations = resolved
                }
                return translatedWord
            }
            return translatedRegion
        }

        pendingRegions = []
        pendingGeneration = nil
        activeScanOrigin = nil
        lastCompletedScanDate = Date()
        consecutiveScanFailures = 0
        showOverlay(answersVisibleWord: answersVisibleWord)
        phase = .showing(regionCount: wordCount(in: translatedRegions))
        if liveMode, liveTask == nil {
            updateLiveMode()
        }
    }

    private func beginnerExplanations(
        for sourceTranslations: [String: String]
    ) async -> [String: String] {
        // Kept by the word and the English it was explained from, not by the
        // word alone. With sentence glosses one Danish word can arrive with
        // two senses — "får" as "gets" in one sentence and "sheep" in the
        // next — and the first explanation built would otherwise have been
        // shown for both.
        func cacheKey(_ source: String) -> String {
            source + "\u{1F}" + (sourceTranslations[source] ?? source)
        }
        var result: [String: String] = [:]
        for source in sourceTranslations.keys {
            if let cached = beginnerExplanationCache[cacheKey(source)] {
                result[source] = cached
            } else if let local = beginnerGlossService.localExplanation(
                for: source
            ) {
                result[source] = local
                beginnerExplanationCache[cacheKey(source)] = local
            }
        }

        let missing = sourceTranslations.keys
            .filter { result[$0] == nil }
            .sorted()
        guard !missing.isEmpty, wordBridgeEngineReady else {
            return result
        }

        do {
            let englishWords = missing.map {
                sourceTranslations[$0] ?? $0
            }
            let explanations = try await wordBridgeTranslationService
                .explainTargetWordsInSourceLanguage(englishWords)
            guard !Task.isCancelled else {
                return result
            }
            for (source, explanation) in zip(missing, explanations) {
                let cleaned = beginnerGlossService.clean(
                    explanation: explanation
                )
                guard !cleaned.isEmpty else {
                    continue
                }
                result[source] = cleaned
                beginnerExplanationCache[cacheKey(source)] = cleaned
            }
        } catch {
            wordBridgeEngineReady = false
        }
        return result
    }

    private func adaptiveWordBridges(
        from danishExplanations: [String: String]
    ) async -> [String: AdaptiveSentenceBridge] {
        guard !danishExplanations.isEmpty else {
            return [:]
        }

        var needed = Set<String>()
        for explanation in danishExplanations.values {
            needed.formUnion(
                adaptiveWordBridgeService.wordsNeedingEnglish(
                    in: explanation,
                    stateForWord: languageTransferState(for:)
                )
            )
        }
        for word in needed where wordBridgeTranslationCache[word] == nil {
            if let cached = translationCache[word] {
                wordBridgeTranslationCache[word] = cached
            }
        }
        let missing = needed
            .filter { wordBridgeTranslationCache[$0] == nil }
            .sorted()
        if !missing.isEmpty,
           let translated = try? await translationsWithLocalRecovery(missing) {
            guard !Task.isCancelled else {
                return [:]
            }
            for (danish, english) in zip(missing, translated) {
                if !translationQualityService.needsRetry(
                    source: danish,
                    translation: english
                ) {
                    wordBridgeTranslationCache[danish] = english
                }
            }
        }
        let currentTranslations = Dictionary(
            uniqueKeysWithValues: needed.compactMap { word in
                wordBridgeTranslationCache[word].map { (word, $0) }
            }
        )

        return danishExplanations.mapValues { explanation in
            adaptiveWordBridgeService.bridge(
                danishSentence: explanation,
                englishByDanishWord: currentTranslations,
                focusWord: "",
                stateForWord: languageTransferState(for:)
            )
        }
    }

    private func languageTransferState(
        for word: String
    ) -> LanguageTransferState {
        let level = learnerProfileStore.progress(
            for: word
        ).effectiveKnowledgeLevel()
        return LanguageTransferState.forKnowledgeLevel(level)
    }

    private func showOverlay(answersVisibleWord: Bool = false) {
        overlayController.show(
            regions: translatedRegions,
            autoSpeak: autoSpeak,
            hoverDelay: hoverDelay,
            hotKeyConfiguration: hotKeyConfiguration,
            bridgeConfiguration: bridgeConfiguration,
            answersVisibleWord: answersVisibleWord
        )
    }

    private func refreshOverlayPreferences() {
        guard learningModeActive, !translatedRegions.isEmpty else {
            return
        }
        showOverlay()
    }

    private func translationsWithLocalRecovery(
        _ sourceTexts: [String]
    ) async throws -> [String] {
        let primary = try await argosTranslationService.translate(sourceTexts)
        try Task.checkCancellation()
        let retryIndexes = sourceTexts.indices.filter {
            translationQualityService.needsRetry(
                source: sourceTexts[$0],
                translation: primary[$0]
            )
        }
        guard !retryIndexes.isEmpty else {
            return primary
        }

        let retrySources = retryIndexes.map {
            sourceTexts[$0].lowercased()
        }
        let retryTranslations = try? await argosTranslationService.translate(
            retrySources
        )
        try Task.checkCancellation()
        var retryByIndex: [Int: String] = [:]
        if let retryTranslations {
            for (index, translation) in zip(
                retryIndexes,
                retryTranslations
            ) {
                retryByIndex[index] = translation
            }
        }

        return sourceTexts.indices.map { index in
            translationQualityService.bestTranslation(
                source: sourceTexts[index],
                primary: primary[index],
                lowercaseRetry: retryByIndex[index]
            )
        }
    }

    private func updateLiveMode() {
        liveTask?.cancel()
        liveTask = nil

        guard liveMode, screenPermissionGranted, learningModeActive else {
            resumeDetectionFromIdle()
            return
        }

        liveTask = Task { [weak self] in
            while !Task.isCancelled {
                guard self?.learningModeActive == true else {
                    return
                }
                let idleDuration = self?.systemIdleMonitor
                    .idleDuration() ?? 0
                let shouldSuspend = PowerSavingPolicy.shouldSuspend(
                    enabled: self?.powerSavingEnabled ?? false,
                    learningModeActive: self?.learningModeActive ?? false,
                    idleDuration: idleDuration
                )

                if shouldSuspend {
                    if self?.detectionSuspendedForIdle == false {
                        self?.detectionSuspendedForIdle = true
                    }
                    try? await Task.sleep(
                        for: PowerSavingPolicy.suspendedPollInterval
                    )
                    continue
                }

                if self?.detectionSuspendedForIdle == true {
                    self?.resumeDetectionFromIdle()
                }

                try? await Task.sleep(
                    for: PowerSavingPolicy.activePollInterval,
                    tolerance: PowerSavingPolicy.activePollTolerance
                )
                guard !Task.isCancelled, let self else {
                    return
                }
                let cursor = NSEvent.mouseLocation
                if self.phase.isWorking,
                   let origin = self.activeScanOrigin {
                    if ScanSchedulingPolicy.shouldReplaceActiveScan(
                        origin: origin,
                        current: cursor,
                        estimatedTextHeight: self.estimatedTextHeight
                    ) {
                        self.requestScan(at: cursor)
                    }
                    continue
                }
                guard self.shouldScan(
                    at: cursor,
                    now: Date(),
                    idleDuration: idleDuration
                ) else {
                    continue
                }
                self.requestScan(at: cursor)
            }
        }
    }

    private func resumeDetectionFromIdle() {
        guard detectionSuspendedForIdle else {
            return
        }
        news.cancelGeneration()
        detectionSuspendedForIdle = false
        lastCapturePoint = nil
        lastCaptureDate = nil
    }

    private func shouldScan(
        at cursor: CGPoint,
        now: Date,
        idleDuration: TimeInterval
    ) -> Bool {
        guard !phase.isWorking else {
            return false
        }
        guard !overlayController.isHoldingInteraction else {
            return false
        }
        let refreshInterval = PowerSavingPolicy.stationaryRefreshInterval(
            idleDuration: idleDuration
        )

        // Asked first because it is arithmetic on two points, where the reuse
        // test below measures every word of the last reading against the
        // pointer. A pointer that has neither moved far enough nor waited long
        // enough cannot start a scan whatever that reading holds, and that is
        // the state a reader spends most of a page in.
        if let lastCapturePoint, let lastCaptureDate {
            let movement = hypot(
                cursor.x - lastCapturePoint.x,
                cursor.y - lastCapturePoint.y
            )
            let movementThreshold = min(
                max((estimatedTextHeight ?? 18) * 0.7, 9),
                30
            )
            guard movement >= movementThreshold
                || now.timeIntervalSince(lastCaptureDate) >= refreshInterval
            else {
                return false
            }
        }

        if let lastCompletedScanDate,
           ScanSchedulingPolicy.canReuseRecognizedWord(
               at: cursor,
               in: translatedRegions,
               resultAge: now.timeIntervalSince(lastCompletedScanDate),
               refreshInterval: refreshInterval
           ) {
            return false
        }
        return true
    }

    private func cursorVelocity(
        at cursor: CGPoint,
        now: Date
    ) -> CursorVelocity {
        guard let lastCapturePoint, let lastCaptureDate else {
            return .zero
        }
        let interval = max(
            now.timeIntervalSince(lastCaptureDate),
            0.05
        )
        return CursorVelocity(
            dx: (cursor.x - lastCapturePoint.x) / interval,
            dy: (cursor.y - lastCapturePoint.y) / interval
        )
    }

    private func wordCount(in regions: [TextRegion]) -> Int {
        regions.reduce(0) { $0 + $1.words.count }
    }

    private func logLatency(
        _ stage: String,
        since start: ContinuousClock.Instant
    ) {
        let duration = start.duration(to: latencyClock.now).components
        let milliseconds = Double(duration.seconds) * 1_000
            + Double(duration.attoseconds) / 1_000_000_000_000_000
        latencyLogger.debug(
            "\(stage, privacy: .public)=\(milliseconds, privacy: .public)ms"
        )
    }

    private func clearPermissionRequestState() {
        screenPermissionWasRequested = false
        UserDefaults.standard.set(
            false,
            forKey: Keys.screenPermissionWasRequested
        )
    }

    private func refreshLearnerProfileSummary(
        recalculateFamiliar: Bool = true
    ) {
        learnerTrackedWordCount = learnerProfileStore.trackedWordCount
        if recalculateFamiliar {
            learnerFamiliarWordCount = learnerProfileStore.familiarWordCount()
        }
    }

    private func saveHotKeyConfiguration() {
        guard let data = try? JSONEncoder().encode(hotKeyConfiguration) else {
            return
        }
        UserDefaults.standard.set(data, forKey: Keys.hotKeyConfiguration)
    }

    private func saveBridgeConfiguration() {
        guard let data = try? JSONEncoder().encode(bridgeConfiguration) else {
            return
        }
        UserDefaults.standard.set(data, forKey: Keys.bridgeConfiguration)
    }

    private func releaseUnusedTranslationWorkers() {
        let wordBridgeNeeded = bridgeConfiguration.showsWordBridge
        let translationNeeded = bridgeConfiguration.hasVisibleBridge
        Task {
            if !wordBridgeNeeded {
                await wordBridgeTranslationService.shutdown()
            }
            if !translationNeeded {
                await argosTranslationService.shutdown()
                await contextualGlossService.shutdown()
            }
        }
    }

    private func warmResourcesForActivation() {
        activationWarmUpTask?.cancel()
        let needsTranslation = bridgeConfiguration.hasVisibleBridge
        let needsWordBridge = bridgeConfiguration.showsWordBridge
        // Loading the model takes a few seconds and happens off to the side:
        // reading starts on word-at-a-time translation and picks up sentence
        // glosses once the model answers.
        contextualWarmUpTask?.cancel()
        if needsTranslation,
           contextualGlossesEnabled,
           contextualGlossService.isInstalled,
           !contextualGlossCoordinator.hasFailed {
            contextualWarmUpTask = Task { [weak self] in
                guard let self else {
                    return
                }
                contextualGlossStatus = "Starting the model"
                let ready = await contextualGlossService.isReady()
                guard !Task.isCancelled else {
                    return
                }
                contextualGlossStatus = ready
                    ? "Ready"
                    : "Could not start the model"
            }
        }
        activationWarmUpTask = Task { [weak self] in
            guard let self else {
                return
            }
            async let captureWarmUp: Void = captureService.warmUp()
            async let recognitionWarmUp: Void = ocrService.warmUp()
            async let translationWarmUp: Void = {
                guard needsTranslation else {
                    return
                }
                await self.argosTranslationService.warmUp()
            }()
            async let wordBridgeWarmUp: Void = {
                guard needsWordBridge else {
                    return
                }
                await self.wordBridgeTranslationService.warmUpWordBridge()
            }()
            _ = await (
                captureWarmUp,
                recognitionWarmUp,
                translationWarmUp,
                wordBridgeWarmUp
            )
        }
    }

    private func scheduleTranslationWorkerShutdown() {
        activationWarmUpTask?.cancel()
        activationWarmUpTask = nil
        contextualWarmUpTask?.cancel()
        contextualWarmUpTask = nil
        translationShutdownTask?.cancel()
        translationShutdownTask = Task { [weak self] in
            do {
                try await Task.sleep(for: .seconds(20))
            } catch {
                return
            }
            guard let self, !learningModeActive else {
                return
            }
            await argosTranslationService.shutdown()
            await wordBridgeTranslationService.shutdown()
            await contextualGlossService.shutdown()
            if contextualGlossesInstalled {
                refreshContextualGlossStatus()
            }
            translationShutdownTask = nil
        }
    }

    private func applyHotKeyConfiguration() {
        if hasStarted {
            hotKeyService.register(
                shortcut: hotKeyConfiguration.toggleLearning
            )
        }
        refreshOverlayPreferences()
    }

    private func showLearnerProfileError(
        title: String,
        error: Error
    ) {
        learnerDataMessage = nil
        let alert = NSAlert()
        alert.messageText = title
        alert.informativeText = error.localizedDescription
        alert.alertStyle = .warning
        alert.addButton(withTitle: "OK")
        alert.runModal()
    }

    private static func exportDateString(_ date: Date = Date()) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.calendar = Calendar(identifier: .gregorian)
        formatter.dateFormat = "yyyy-MM-dd"
        return formatter.string(from: date)
    }

    private static func wordCountDescription(_ count: Int) -> String {
        "\(count) \(count == 1 ? "word" : "words")"
    }

    private static func recordCountDescription(_ count: Int) -> String {
        "\(count) \(count == 1 ? "record" : "records")"
    }

    private static func removeObsoleteLearningPreferences(
        from defaults: UserDefaults
    ) {
        [
            "translationMode",
            "explanationMode",
            "sentenceBridgeEnabled"
        ].forEach(defaults.removeObject(forKey:))
    }

    private enum Keys {
        static let liveMode = "liveMode"
        static let powerSavingEnabled = "powerSavingEnabled"
        static let autoSpeak = "autoSpeak"
        static let hoverDelay = "hoverDelay"
        static let hotKeyConfiguration = "hotKeyConfiguration"
        static let bridgeConfiguration = "learningBridgeConfiguration"
        static let screenPermissionWasRequested = "screenPermissionWasRequested"
        static let contextualGlossesEnabled = "contextualGlossesEnabled"
        static let wordBookAdoptedProfile = "wordBook.adoptedProfile"
    }
}

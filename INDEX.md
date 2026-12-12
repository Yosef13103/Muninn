# Codebase Index: integration-unqualified

> Generated: 2026-12-09 06:17:54 UTC | Files: 1044 | Lines: 264480
> Languages: C (23), C# (887), C++ (23), CSS (2), HTML (1), JSON (9), JavaScript (8), Markdown (14), Python (41), TypeScript (35), XML (1)

## Directory Structure

```
integration-unqualified/
  AGENTS.md
  BUILD.md
  CONTRIBUTING.md
  INDEX.md
  PRIVACY.md
  PUBLICATION-REVIEW.md
  README.md
  SECURITY.md
  THIRD-PARTY-NOTICES.md
  packaging/
    AppxManifest.xml
  scripts/
    obs-runtime-32.2.2.json
    obs-runtime-33.0.3.json
  src/
    Muninn.Web/
      index.html
      package-lock.json
      package.json
      scripts/
        test.mjs
        tests/
          bridge.test.mjs
          editor.test.mjs
          store.test.mjs
          support.mjs
          ui.test.mjs
        verify-waveform-wire.mjs
      src/
        App.tsx
        bridge/
          client.ts
          errors.ts
          schema.ts
          types.ts
        components/
          AnnotationPanel.tsx
          CaptureMenu.tsx
          ClipCard.tsx
          ClipView.tsx
          CropEditor.tsx
          EditTimeline.tsx
          EditorPanel.tsx
          Gallery.tsx
          Games.tsx
          Rail.tsx
          Settings.tsx
          Shell.tsx
          Sidebar.tsx
          TitleBar.tsx
          common.tsx
          settingsCatalog.ts
        desktop.css
        env.d.ts
        lib/
          format.ts
          geometry.ts
          presentation.ts
          shortcuts.ts
          surface.ts
          unavailable.ts
        main.tsx
        muninn-v2.css
        state/
          draftWrites.ts
          editor.ts
          playback.ts
          store.ts
          ui.ts
      tests/
        playback.check.mjs
      tsconfig.json
      vite.config.ts
    QuickClip/
      App.Update.cs
      App.xaml.cs
      AppProfile.cs
      AppSettings.cs
      AudioTrack.cs
      ClipSharing.cs
      Controls/
        AnimatedReveal.cs
        AppVolumeControl.xaml.cs
        CropController.cs
        FullscreenPopup.cs
        RecordingAreaPreview.cs
        ResponsiveCards.cs
        SeekMarkerOverlay.cs
        SwitchVisual.cs
        TimelineBar.cs
        TimelineState.cs
        VideoHost.cs
        WaveformLane.cs
      Diagnostics/
        DevelopmentDiagnostics.cs
        DiagnosticBuffer.cs
        DiagnosticSession.cs
        LiveResourceSampler.cs
        Log.cs
        ObsHostMemorySample.cs
        ProcessMemorySample.cs
      DiscordPlaceholderImage.cs
      Discovery/
        BattleNetAgentDatabase.cs
        CatalogClaims.cs
        CatalogPaths.cs
        EpicManifestParser.cs
        GameCatalogIndex.cs
        GameCatalogModels.cs
        GameCatalogRefresh.cs
        GameCatalogService.cs
        GameCatalogSettings.cs
        GameDiscoveryCoordinator.cs
        GameProfileStore.cs
        GameRecordingPolicy.cs
        GameRecordingPreset.cs
        GogRegistry.cs
        LauncherDiscovery.cs
        LocalLaunchers.cs
        ManualGameInput.cs
        RecordingProfileSelection.cs
        SharedGameOwnership.cs
        SteamManifestParser.cs
        StoreDiscoveryPreferences.cs
      Gallery/
        ClipAnnotationActions.cs
        ClipDeletion.cs
        ClipDetails.cs
        ClipLibrary.cs
        ClipNaming.cs
        GalleryClipFilter.cs
        GalleryCollectionFolder.cs
        GalleryDayFeed.cs
        GalleryDiskFolders.cs
        GalleryFolderSort.cs
        ProjectMemberRecovery.cs
        ProjectMetadataWrite.cs
        ProjectWorkspace.cs
        Projects.cs
      GlobalUsings.cs
      InterfaceScale.cs
      Library/
        BetaDiskUsage.cs
        ClipEditDraft.cs
        EditorRecovery.cs
        ExcludedFolders.cs
        GalleryReadScope.cs
        GameOrganizationSelection.cs
        LibraryAnnotations.cs
        LibraryCollectionAssignment.cs
        LibraryCollectionManagement.cs
        LibraryCollections.cs
        LibraryDatabase.cs
        LibraryDiscoveredTitleFolders.cs
        LibraryFiles.cs
        LibraryGallery.cs
        LibraryGameStatistics.cs
        LibraryIndex.cs
        LibraryIndexActivity.cs
        LibraryLabelConversion.cs
        LibraryModels.cs
        LibraryNewBadges.cs
        LibraryPhysicalFolderTags.Recovery.cs
        LibraryPhysicalFolderTags.cs
        LibraryQueries.cs
        LibraryRecordedCollections.cs
        LibraryReferenceCollections.cs
        LibraryRemux.cs
        LibraryRemuxCommit.cs
        LibraryRemuxProofBindings.cs
        LibraryRemuxRestore.cs
        LibraryReplayOriginalCleanup.cs
        LibraryReplayStorage.cs
        LibraryReplayUnionSummaries.cs
        LibraryReplayUnions.cs
        LibraryScopedTags.cs
        LibraryTagColors.cs
        LibraryTagManagement.cs
        LibraryTrash.cs
        ManagedLibraryArea.cs
        NativeReplayOverlapWorkflow.cs
        NativeShellStorage.cs
        NativeStorageAccounting.cs
        NativeTrashJournal.SharedPreview.cs
        NativeTrashJournal.cs
        PersonalLibrary.cs
        RangeExportDetails.cs
        RecordingCollections.ObservedVariant.cs
        RecordingCollections.cs
        RecordingDestinationMedia.cs
        ReplayDiskAdmission.cs
        ReplayStorageJournal.cs
        SaveDeadline.cs
        SavedRecordingFolders.cs
        TrashRetentionPolicy.cs
      MainWindow.Activity.cs
      MainWindow.Chrome.cs
      MainWindow.GalleryOpen.cs
      MainWindow.MediaJobs.cs
      MainWindow.Render.cs
      MainWindow.xaml.cs
      Media/
        AddedSound.cs
        EditorExportService.Execution.cs
        EditorExportService.cs
        EditorParts.cs
        EditorReplacement.cs
        EditorSound.cs
        Export.cs
        ExportProcessScope.cs
        ExternalSoundWaveform.cs
        Formats.cs
        FrameScreenshots.cs
        LanShareSession.cs
        MediaInfo.cs
        MediaJobReveal.cs
        MediaJobs.cs
        MediaOwnership.cs
        MediaProbeCache.cs
        MediaProcessing.cs
        MediaRange.cs
        MediaRemux.cs
        MediaRemuxAacEdits.cs
        MediaRemuxProof.cs
        MediaRemuxVerification.cs
        Montage.cs
        MontagePublication.cs
        MotionBlur.cs
        MultiRangeExportGraph.cs
        ShareCopy.cs
        ShareDestination.cs
        TargetSizeExport.cs
        VerifiedWaveformCache.cs
        Waveform.cs
      Mpv/
        MpvMontagePreview.cs
        MpvNative.cs
        MpvPlayer.cs
        MpvRetainedControls.cs
        MpvSoftwarePreview.cs
        PreviewAudio.cs
        VideoPreviewZoom.cs
        VideoPreviewZoomController.cs
      NativeUi/
        BetaLibraryPresentation.cs
        EditorLayout.cs
        GalleryHoverLifetime.cs
        LayoutMotion.cs
        ModeSelector.cs
        NativeActivityPanel.cs
        NativeBannerSample.cs
        NativeCaptureStatus.cs
        NativeCropEditor.cs
        NativeCustomThemeCard.Authoring.cs
        NativeCustomThemeCard.Files.cs
        NativeCustomThemeCard.cs
        NativeDiscordSettings.cs
        NativeEditView.cs
        NativeExternalSoundLane.cs
        NativeFileDropLease.cs
        NativeGainMath.cs
        NativeGalleryWatcher.cs
        NativeGameActions.cs
        NativeGameArtwork.cs
        NativeGamePresentation.cs
        NativeGameProfileDialog.cs
        NativeGamesView.cs
        NativeJobStorageBanners.cs
        NativeLibrarySession.Copy.cs
        NativeLibrarySession.DragOut.cs
        NativeLibrarySession.Overlap.cs
        NativeLibrarySession.PhysicalFolderTags.cs
        NativeLibrarySession.Remux.cs
        NativeLibrarySession.ShellStorage.cs
        NativeLibrarySession.TagOrganization.cs
        NativeLibrarySession.cs
        NativeLiveReorder.cs
        NativeMediaActionStrip.cs
        NativeMediaHeaderLayout.cs
        NativeMontagePreview.cs
        NativeOverlapModel.cs
        NativePointerSlider.cs
        NativePopupPlacement.cs
        NativePreviewGate.cs
        NativeProjectClipChooser.cs
        NativeRecordingPreviewPopover.Presentation.cs
        NativeRecordingPreviewPopover.cs
        NativeReplayDuration.cs
        NativeRetainedPlayer.cs
        NativeSettingCommit.cs
        NativeSettingsInfoButton.cs
        NativeSettingsView.Audio.cs
        NativeSettingsView.CaptureMethods.cs
        NativeSettingsView.DiagnosticEvents.cs
        NativeSettingsView.DiagnosticHistory.cs
        NativeSettingsView.Discord.cs
        NativeSettingsView.Displays.cs
        NativeSettingsView.ExcludedFolders.cs
        NativeSettingsView.ExternalPlayer.cs
        NativeSettingsView.Feedback.cs
        NativeSettingsView.FeedbackSamples.cs
        NativeSettingsView.FeedbackServices.cs
        NativeSettingsView.LibraryPreferences.cs
        NativeSettingsView.MicrophoneCheck.cs
        NativeSettingsView.Presentation.cs
        NativeSettingsView.RecommendedQuality.cs
        NativeSettingsView.RecordingBindings.cs
        NativeSettingsView.RecordingManualDesktop.cs
        NativeSettingsView.Remaining.cs
        NativeSettingsView.ServiceBindings.cs
        NativeSettingsView.Setup.cs
        NativeSettingsView.Sizing.cs
        NativeSettingsView.Status.cs
        NativeSettingsView.Themes.cs
        NativeSettingsView.Updates.cs
        NativeSettingsView.Utilities.cs
        NativeSettingsView.cs
        NativeSetupRipple.cs
        NativeShellActivity.cs
        NativeShellSection.cs
        NativeSoundWaveform.cs
        NativeThemeAuthoring.cs
        NativeThemeCardLayout.cs
        NativeThemeDraft.cs
        NativeThemeInspector.cs
        NativeThemePreferences.cs
        NativeThemeSample.cs
        NativeTimeline.cs
        NativeTrashWorkspace.cs
        NativeWindow.Activity.cs
        NativeWindow.AddedSound.cs
        NativeWindow.Chrome.cs
        NativeWindow.ClipDetails.cs
        NativeWindow.Collections.cs
        NativeWindow.Copy.cs
        NativeWindow.Destination.cs
        NativeWindow.DragOut.cs
        NativeWindow.ExternalPlayer.cs
        NativeWindow.FolderOverview.cs
        NativeWindow.GalleryDesign.cs
        NativeWindow.GalleryHover.cs
        NativeWindow.GalleryWatch.cs
        NativeWindow.GalleryZoom.cs
        NativeWindow.GameClipRouting.cs
        NativeWindow.GameOrganization.cs
        NativeWindow.GameSaveLocation.cs
        NativeWindow.GameStatistics.cs
        NativeWindow.LibraryDialogLayout.cs
        NativeWindow.LibraryRecovery.cs
        NativeWindow.LiveResources.cs
        NativeWindow.Media.cs
        NativeWindow.NewBadges.cs
        NativeWindow.Operations.cs
        NativeWindow.OverlapContext.cs
        NativeWindow.OverlapReview.cs
        NativeWindow.Overlay.cs
        NativeWindow.Phone.cs
        NativeWindow.PhysicalFolderTags.cs
        NativeWindow.PlaybackMotion.cs
        NativeWindow.Projects.cs
        NativeWindow.Qualification.cs
        NativeWindow.Recorder.cs
        NativeWindow.ReferenceCollections.cs
        NativeWindow.Remux.cs
        NativeWindow.Screenshots.cs
        NativeWindow.StorageFooter.cs
        NativeWindow.TagOrganization.cs
        NativeWindow.Toast.cs
        NativeWindow.VideoCrop.cs
        NativeWindow.Workspaces.cs
        NativeWindow.xaml.cs
        NativeWorkspaceContracts.cs
        ResizeContinuityOracle.cs
        TimelineViewport.cs
        VIcon.cs
        WatchView.xaml.cs
        WaveformBins.cs
      Recording/
        AudioRouting.cs
        AudioRoutingPreferences.cs
        AudioSourcePlan.cs
        AutomaticRemuxAttempt.cs
        CameraOptions.cs
        CameraPlacement.cs
        CaptureEngine.AudioSignal.cs
        CaptureEngine.Camera.cs
        CaptureEngine.IsolatedAudioPlan.cs
        CaptureEngine.VoiceTap.cs
        CaptureEngine.cs
        CaptureRecoveryPolicy.cs
        CaptureSourcePolicy.cs
        Companion/
          ActivityClassifier.cs
          ActivityProbe.cs
          CoreAudioInterfaces.cs
          DiscordCompositionOptions.cs
          DiscordDisplayAuthorization.cs
          DiscordGroupPolicy.cs
        DiscordConfiguration.cs
        EndpointAudio.cs
        ForegroundGameHandoff.cs
        GameCaptureRouting.cs
        GameDetector.Passive.cs
        GameDetector.cs
        ManualDesktopStatus.cs
        MicrophoneSampleWave.cs
        MicrophoneSignal.cs
        Microphones.cs
        Monitors.cs
        Obs/
          ObsAutomaticAdmission.cs
          ObsGameTarget.cs
          ObsHookEpoch.cs
          ObsHostProcess.cs
          ObsNtBrokerLease.cs
          ObsNtPinnedPayload.cs
          ObsStockModuleGate.cs
          ObsTargetOwner.cs
          ObsTrialSession.cs
        PreferredCaptureAttempt.cs
        ProcessScan.cs
        Recorder.AudioRouting.cs
        Recorder.Camera.cs
        Recorder.CameraSettings.cs
        Recorder.DesktopSettings.cs
        Recorder.Discord.cs
        Recorder.DiscordSettings.cs
        Recorder.DisplaySettings.cs
        Recorder.EncoderSettings.cs
        Recorder.OwnedFixture.cs
        Recorder.Preview.cs
        Recorder.RecommendedQuality.cs
        Recorder.ServiceSettings.cs
        Recorder.SettingsMicrophoneCheck.cs
        Recorder.Setup.cs
        Recorder.Utilities.cs
        Recorder.cs
        RecordingAudioMix.cs
        RecordingLifecycle.cs
        RecordingPresets.cs
        RecordingPreview.cs
        RecordingVideoOptions.cs
        ReplayAdmissionOrder.cs
        ReplayAutoConsolidation.cs
        ReplayMarkers.cs
        ReplayOriginalFormat.cs
        ReplayOverlap.cs
        ReplayOverlapService.cs
        ReplaySegmentCatalog.FolderMoves.cs
        ReplaySegmentCatalog.Proofs.cs
        ReplaySegmentCatalog.Remux.cs
        ReplaySegmentCatalog.Union.cs
        ReplaySegmentCatalog.cs
        SettingsMicrophoneCheck.cs
        SharedReplayExporter.cs
        SharedReplayManifest.cs
        SharedReplayMaterializer.cs
        SharedReplayPlayback.cs
        SharedReplaySourceProtection.cs
        SharedReplayStore.cs
        SharedTimelinePlanner.cs
        StandardReplayPublication.cs
        UtilityRecordingPolicy.cs
        VideoBenchmark.cs
        Voice/
          PhraseMatcher.cs
          Resampler48To16.cs
          SpeechModels.cs
          VoiceClipSettings.cs
          VoiceClipping.cs
          VoiceModelLocation.cs
          VoicePhrase.cs
          VoicePhraseProfile.cs
          VoiceRouting.cs
          VoiceSegmenter.cs
          VoiceThresholds.cs
          VoiceTrigger.cs
          WavFile.cs
          Wsola.cs
      SharingProfiles.cs
      Shell/
        AppHost.cs
        AppVolume.cs
        BackgroundActivity.cs
        CaptureAlertPolicy.cs
        CaptureHealthSignal.cs
        ClipFeedback.cs
        ClipNotificationOverlay.cs
        ClipOverlayImage.cs
        ClipSound.cs
        ClipSoundCustom.cs
        ClipSoundOutput.cs
        CoreAudio.cs
        ExternalPlayer.cs
        FeedbackVisuals.cs
        Hotkey.cs
        MicrophoneIndicatorSignal.cs
        RecordingHotkeys.cs
        RecordingHudView.cs
        RecordingIndicator.cs
        RecordingStartupPreferences.cs
        RecordingStatusIcon.cs
        ShellClipboard.cs
        ShellIntegration.cs
        ShellRecycle.cs
        Startup.cs
        WebmOverlayAnimation.cs
      Themes/
        ThemeDocument.cs
        ThemeGradient.cs
        ThemePalette.cs
        ThemeReadability.cs
        ThemeResources.cs
      Updates/
        AppVersion.cs
        LegacyMigrationBridgePreflight.cs
        LibraryContentProof.cs
        MuninnReleaseFeed.cs
        PersonalInstaller.cs
        PersonalProfileMigration.cs
        ReleaseNotes.cs
        Updater.cs
      Util.cs
      Views/
        AppearanceSettings.xaml.cs
        ClipDeleteDialog.xaml.cs
        ClipDetailsEditor.xaml.cs
        CustomThemeEditor.xaml.cs
        DiagnosticsView.xaml.cs
        EditorSource.cs
        EditorTrimPlayback.cs
        EditorView.Draft.cs
        EditorView.ExternalPlayer.cs
        EditorView.Fullscreen.cs
        EditorView.MediaJobs.cs
        EditorView.Source.cs
        EditorView.xaml.cs
        ExternalPlayerDialogs.cs
        GalleryHoverPreview.cs
        GalleryView.Collections.cs
        GalleryView.Edits.cs
        GalleryView.GameHub.cs
        GalleryView.Overlaps.cs
        GalleryView.SmoothScroll.cs
        GalleryView.Tags.cs
        GalleryView.Zoom.cs
        GalleryView.xaml.cs
        GamesSettingsView.Collections.cs
        GamesSettingsView.Row.cs
        GamesSettingsView.xaml.cs
        LibraryInventory.cs
        ModalDialog.cs
        PlayerView.xaml.cs
        ProjectView.xaml.cs
        RecordingDimensions.cs
        ReplayOverlapWindow.xaml.cs
        SettingsView.Camera.cs
        SettingsView.ClipFeedback.cs
        SettingsView.Discord.cs
        SettingsView.Displays.cs
        SettingsView.EndpointAudio.cs
        SettingsView.Experience.cs
        SettingsView.ExternalPlayer.cs
        SettingsView.GameProfiles.cs
        SettingsView.Hotkeys.cs
        SettingsView.Interface.cs
        SettingsView.Library.cs
        SettingsView.MicrophoneSignal.cs
        SettingsView.RecordingDimensions.cs
        SettingsView.ReplayOverlap.cs
        SettingsView.Startup.cs
        SettingsView.Updates.cs
        SettingsView.xaml.cs
        SharingDialogs.cs
        StorageDashboard.xaml.cs
        TextPrompt.xaml.cs
        WhatsNewView.xaml.cs
      Web/
        AppSnapshotService.cs
        BridgeDispatcher.cs
        BridgeProtocol.cs
        LibraryPageService.cs
        NativeDiskOrganization.cs
        NativeSurfaceHost.cs
        NativeSurfaceLayout.cs
        PlaybackAudioPlan.cs
        PlaybackContract.cs
        PlaybackController.cs
        ThumbnailFlights.cs
        WebBridgeSession.cs
        WebEditDraftService.cs
        WebEditorService.cs
        WebHostLifecycle.cs
        WebHostWindow.cs
        WebLibraryAnnotations.cs
        WebLibraryImport.cs
        WebSettingsService.cs
        WebThumbnailRoute.cs
    QuickClip.Capture/
      Api.cpp
      Audio.cpp
      Audio.h
      CameraCapture.cpp
      CameraCapture.h
      CameraOverlay.cpp
      CameraOverlay.h
      Common.h
      DiscordDwmHost.cpp
      DiscordDwmHost.h
      DiscordLayout.h
      DiscordPlaceholder.cpp
      DiscordPlaceholder.h
      DiscordSource.cpp
      DiscordSource.h
      Engine.cpp
      Engine.h
      GpuScale.cpp
      GpuScale.h
      GroupCapture.cpp
      GroupCapture.h
      IsolatedAudioPlan.cpp
      IsolatedAudioPlan.h
      ObsConsumerPacing.h
      ObsContentHealth.h
      ObsContentSampler.h
      ObsContentSnapshot.h
      ObsDisplayAuthority.h
      ObsTransportLease.h
      QcGameWindow.h
      RecordingPreviewTap.h
      ReplayUnion.cpp
      ReplayUnion.h
      VoiceTap.h
    QuickClip.ObsHost/
      CooperativeProducer/
        Producer.cpp
        Producer.h
        README.md
      ObsExactSelector.cs
      ObsGamePlaceholder.cs
      ObsGameScene.cs
      ObsHookTarget.cs
      ObsPrivateGameTrial.cs
      ObsPrivateInitLayout.cs
      ObsProducerPacing.cs
      ObsSceneNtPublisher.cs
      ObsSharedFrame.cs
      ObsTrialPins.cs
      Program.cs
    QuickClip.ShellExt/
      ShellExt.cpp
  tests/
    Native/
      AvSyncFixture.cpp
      DiscordCompanionHost.cpp
      DiscordLayoutTests.cpp
      LegacyMicEndpointTests.cpp
      ObsConsumerPacingTests.cpp
      ObsContentHealthTests.cpp
      ObsContentSnapshotTests.cpp
      ObsDisplayAuthorityTests.cpp
      ObsWgcMotionProbe.cpp
    QuickClip.Tests/
      AcceptanceGalleryProjectionTests.cs
      AcceptanceGameDetailsTests.cs
      AcceptanceKeycapRenderTests.cs
      AddedSoundTests.cs
      AnimatedRevealTests.cs
      AppVolumeTests.cs
      AudioRoutingPersistenceTests.cs
      AudioRoutingTests.cs
      AudioRoutingTransactionTests.cs
      AudioSourcePlanTests.cs
      AutomaticRemuxAdmissionTests.cs
      AvSyncOracle.cs
      AvSyncOracleTests.cs
      BackgroundActivityTests.cs
      BetaLibraryPresentationTests.cs
      BetaOwnerWave1Contracts.cs
      BetaRecordingPolicyTests.cs
      BetaUiLifecycleTests.cs
      C35OwnerUiGeometryTests.cs
      C38OverlapRecoveryTests.cs
      CameraPlacementTests.cs
      CameraSettingsTests.cs
      CaptureAlertPolicyTests.cs
      CaptureEngineTests.cs
      CaptureHealthSignalTests.cs
      CapturePolicyTests.cs
      CaptureRecoveryPolicyTests.cs
      CaptureSourcePolicyTests.cs
      CatalogExecutableApprovalTests.cs
      CatalogSourceMutationTests.cs
      ClipAnnotationActionsTests.cs
      ClipDeletionTests.cs
      ClipDetailsAutosaveTests.cs
      ClipDetailsEditorClearTests.cs
      ClipDetailsTests.cs
      ClipEditDraftTests.cs
      ClipFeedbackTests.cs
      ClipNamingTests.cs
      ClipOverlayDurationTests.cs
      ClipSoundTests.cs
      CustomNotificationSoundTests.cs
      DesktopCapturePolicyTests.cs
      DevelopmentDiagnosticsTests.cs
      DiagnosticSessionTests.cs
      DiscordDisplayAuthorizationTests.cs
      DiscordGroupPolicyTests.cs
      DiscordLayoutSettingsTests.cs
      DiscordMinimizedCaptureSourceTests.cs
      DiscordReplayLayoutTests.cs
      DisplayAndFeedbackAuditTests.cs
      DisplaySelectionTests.cs
      EditorPartsTests.cs
      EditorPlaybackTests.cs
      EditorPreviewInitializationTests.cs
      EditorRangeExportSpanTests.cs
      EditorRetentionDiagnosticsTests.cs
      EditorSourceTests.cs
      EditorTimelineInteractionTests.cs
      EncoderAvailabilityDispatcherTests.cs
      EndpointAudioTests.cs
      EpicManifestTests.cs
      ExploreEditorHiddenTests.cs
      ExploreIndependentQualificationTests.cs
      ExploreRecordingPolicyTests.cs
      ExportTests.cs
      ExternalPlayerTests.cs
      FB1203ReorderTests.cs
      FeedbackAssetDecodeTests.cs
      FeedbackRendererTests.cs
      FriendlyDurationTests.cs
      FrontendWindowAcceptanceTests.cs
      GalleryChronologyTests.cs
      GalleryDayFeedTests.cs
      GalleryDiskFolderTests.cs
      GalleryFolderSortTests.cs
      GalleryHoverLifetimeTests.cs
      GalleryMetadataAutosaveTests.cs
      GalleryMultiTagFilterTests.cs
      GalleryPreviewTests.cs
      GalleryZoomTests.cs
      GameCaptureRoutingTests.cs
      GameCatalogIndexTests.cs
      GameCatalogTests.cs
      GameClipPathsAndTModLoaderTests.cs
      GameDiscoveryActivationTests.cs
      GameDiscoveryCoordinatorTests.cs
      GameDiscoveryCountTests.cs
      GameObservationTests.cs
      GameRecordingProfileTests.cs
      GamesSettingsViewTests.cs
      GogDiscoveryTests.cs
      GuidedSetupRenderTests.cs
      InterfaceScaleTests.cs
      IsolatedAudioPlanV1Tests.cs
      IsolatedAudioPrerequisiteTests.cs
      JobStorageBannerTests.cs
      LauncherDiscoveryTests.cs
      LegacyMicrophoneStartupPlanTests.cs
      LibraryCollectionTests.cs
      LibraryGalleryTests.cs
      LibraryGameStatisticsTests.cs
      LibraryIndexTests.cs
      LibraryMetadataIsolationTests.cs
      LibraryMutationIsolationTests.cs
      LibraryNewBadgeTests.cs
      LibraryRemuxTests.cs
      LibrarySourceIsolationTests.cs
      LibraryTagManagementTests.cs
      LiveFreshDefaultsTests.cs
      LiveIndependentQualificationTests.cs
      LogTests.cs
      LogicTests.cs
      ManagedLibraryAreaTests.cs
      ManagedLibraryControlTests.cs
      ManagedReplayStorageTests.cs
      ManualGameInputTests.cs
      MediaFixture.cs
      MediaJobsTests.cs
      MediaRemuxTests.cs
      MediaTransportTests.cs
      MemoryRetentionTests.cs
      MenuPackageTests.cs
      MicrophoneIndicatorSignalTests.cs
      MicrophoneSampleWaveTests.cs
      MicrophoneSignalTests.cs
      MkvGalleryCacheTests.cs
      ModalDialogTests.cs
      MontagePreviewMediaTests.cs
      MotionBlurTests.cs
      MpvSoftwarePreviewTests.cs
      MultiRangeExportTests.cs
      MultiRangeMetadataTests.cs
      MuninnIdentityTests.cs
      MuninnReleaseFeedTests.cs
      NativeActivityPanelTests.cs
      NativeAudioPreferencesTests.cs
      NativeAudioSourcesTests.cs
      NativeAudioTimelineTests.cs
      NativeBannerSampleTests.cs
      NativeCameraTests.cs
      NativeDiscordSettingsFinishTests.cs
      NativeEditorGainControlTests.cs
      NativeEditorScopeMediaTests.cs
      NativeEditorStemMediaTests.cs
      NativeExplorerDragOutTests.cs
      NativeFeedbackAdmissionTests.cs
      NativeGainMathTests.cs
      NativeGalleryHoverIntegrationTests.cs
      NativeGalleryLiveFeedbackTests.cs
      NativeGalleryMenuLifecycleTests.cs
      NativeGalleryOutputFirstPassTests.cs
      NativeGalleryRefreshTests.cs
      NativeGalleryStabilityTests.cs
      NativeGalleryVisualComparisonTests.cs
      NativeGalleryWatcherTests.cs
      NativeGameClipRoutingTests.cs
      NativeGameOrganizationFirstPassTests.cs
      NativeGamePresentationWave4Tests.cs
      NativeGameProfileDialogTests.cs
      NativeGamesWorkspaceTests.cs
      NativeInteractionOverlayTests.cs
      NativeLibraryDialogFeedbackTests.cs
      NativeManualGameActionsTests.cs
      NativeMontageCompletionTests.cs
      NativeMontageOverlayTests.cs
      NativeNotificationPageTests.cs
      NativeNotificationRichTests.cs
      NativeOverlapReviewTests.cs
      NativeOverlayDialogSourceTests.cs
      NativeOverlayTests.cs
      NativeOwnerFeedbackTests.cs
      NativePointerSliderTests.cs
      NativePreviewGateTests.cs
      NativeProjectClipChooserTests.cs
      NativeRangeMathTests.cs
      NativeRecorderIntegrationTests.cs
      NativeRecorderSettingsWave2PersistenceTests.cs
      NativeRecorderSettingsWave2Tests.cs
      NativeRecordingFolderOverlayTests.cs
      NativeRecordingPreviewPanelTests.cs
      NativeRecoveryFeedbackTests.cs
      NativeResponsiveWaveTests.cs
      NativeRetainedReplayPreviewTests.cs
      NativeSettingsAcceptanceRecTests.cs
      NativeSettingsPresentationTests.Camera.cs
      NativeSettingsPresentationTests.Diagnostics.cs
      NativeSettingsPresentationTests.ExploreRecording.cs
      NativeSettingsPresentationTests.Rec05Journeys.cs
      NativeSettingsPresentationTests.SettingsCleanup.cs
      NativeSettingsPresentationTests.V22Assets.cs
      NativeSettingsPresentationTests.V22P8.cs
      NativeSettingsPresentationTests.cs
      NativeSettingsRecordingBindingsTests.cs
      NativeSettingsServiceBindingsTests.cs
      NativeSettingsThemeWorkflowTests.cs
      NativeSetupCompletionPresentationTests.cs
      NativeSharedRangeTests.cs
      NativeShellActivityTests.cs
      NativeShellChromeTests.cs
      NativeShellStorageTests.cs
      NativeSoundWaveLifetimeTests.cs
      NativeStorageAccountingTests.cs
      NativeThemeAuthoringTests.cs
      NativeThemeCardTests.cs
      NativeThemePreferencesTests.cs
      NativeTrashBatchMediaTests.cs
      NativeTrashJournalTests.cs
      NativeTrashPolicyAdmissionTests.cs
      NativeTrashWorkspaceTests.cs
      NativeUtilityOverlayTests.cs
      NativeVii01ShellTests.cs
      ObsAcquisitionDiagnosticsTests.cs
      ObsAutomaticAdmissionTests.cs
      ObsExactSelectorTests.cs
      ObsFallbackSafetyTests.cs
      ObsGameBridgeTests.cs
      ObsGameTargetTests.cs
      ObsHookEpochTests.cs
      ObsHostProcessTests.cs
      ObsMemoryDiagnosticsTests.cs
      ObsModuleLocalUpdaterTests.cs
      ObsNtBrokerLeaseTests.cs
      ObsNtTransportTests.cs
      ObsPrivateInitLayoutTests.cs
      ObsProducerPacingTests.cs
      ObsStockModuleGateTests.cs
      OfflineReplayJourneyFinishTests.cs
      OptInTests.cs
      OwnedBundledObsBaselineTests.cs
      OwnedCapturePerformanceTests.cs
      OwnedPortalObsMemoryTests.cs
      OwnedPortalObsProbeTests.cs
      OwnedUtilityFixtureTests.cs
      OwnedWgcReferenceMemoryTests.cs
      Pass4OwnerFeedbackTests.cs
      PassiveGameObservationTests.cs
      PersonalCaptureGuidanceTests.cs
      PersonalProfileMigrationTests.cs
      PersonalUpdaterTests.cs
      PhysicalFolderTagTests.cs
      PostShareMediaStatusTests.cs
      PreferredCaptureAttemptTests.cs
      PreviewMixTests.cs
      ProfileTests.cs
      ProjectMemberRecoveryTests.cs
      ProjectTests.cs
      ProjectVerifiedLoadTests.cs
      ProjectWorkspaceTests.cs
      REC01PrimaryJourneyTests.cs
      RecordedPublicationIngestionTests.cs
      RecorderServiceSettingsTests.cs
      RecordingAudioMixTests.cs
      RecordingDefaultsTests.cs
      RecordingDimensionsTests.cs
      RecordingFeedbackReadinessTests.cs
      RecordingHotkeysTests.cs
      RecordingLifecycleTests.cs
      RecordingMetadataCompatibilityTests.cs
      RecordingPreviewTests.cs
      RecordingProfileSelectionTests.cs
      RecordingSettingsServiceTests.cs
      RecordingSettingsViewTests.cs
      RecordingStatusIconTests.cs
      RecordingTests.cs
      RecordingVideoOptionsTests.cs
      RecycleBinTests.cs
      ReleaseNotesTests.cs
      RemuxResultTests.cs
      ReplacementRecoveryTests.cs
      ReplayAutoConsolidationTests.cs
      ReplayDiskAdmissionTests.cs
      ReplayOverlapMediaTests.cs
      ReplayOverlapSettingsTests.cs
      ReplayOverlapTests.cs
      ReplayPublicationTimingTests.cs
      ReplayRuntimeTests.cs
      ReplaySegmentCatalogTests.cs
      ResizeContinuityOracleTests.cs
      SavedRecordingFoldersTests.cs
      SeekMarkerOverlayTests.cs
      SettingsExperienceTests.cs
      SettingsMicrophoneCheckTests.cs
      SettingsRailTests.cs
      ShareRetentionTests.cs
      ShareRetryTests.cs
      ShareTests.cs
      SharedGameOwnershipTests.cs
      SharedReplayCaptureAcceptanceTests.cs
      SharedReplayExporterTests.cs
      SharedReplayManifestTests.cs
      SharedReplayPathRaceTests.cs
      SharedReplayPlaybackSafetyTests.cs
      SharedReplayStoreTests.cs
      SharedTimelinePlannerTests.cs
      SharingProfilesTests.cs
      StableCaptureAdmissionTests.cs
      StandardReplayPublicationTests.cs
      StartupTests.cs
      SteamManifestParserTests.cs
      StorageDashboardTests.cs
      StoreDiscoveryPreferencesTests.cs
      TestSetup.cs
      ThemeTests.cs
      ThumbnailFlightTests.cs
      TimelineViewportTests.cs
      TitleBarTests.cs
      UIADEditorLayoutTests.cs
      UpdaterTests.cs
      UtilityRecordingPolicyTests.cs
      V22DesktopContractTests.cs
      V22GalleryReturnTests.cs
      V22MediaMetadataTests.cs
      V22RecorderAuditTests.cs
      V22TimelineContractTests.cs
      VerifiedWaveformCacheTests.cs
      VideoBenchmarkTests.cs
      VoiceClippingTests.cs
      VoiceFixtureTests.cs
      VoiceModelPackagingTests.cs
      VoicePreferencesTests.cs
      VoiceTriggerTests.cs
      VoiceUnitTests.cs
      Wave4SettingsTests.cs
      WaveBContinuityFixture.cs
      WaveBContinuityFixtureTests.cs
      WaveformBinsTests.cs
      WaveformLaneTests.cs
      WaveformProcessLifetimeTests.cs
      WebBridgeTests.cs
      WebEditorExportTests.cs
      WebLibraryAnnotationsTests.cs
      WebLibraryImportTests.cs
      WebNativePlaybackMediaTests.cs
      WebSettingsServiceTests.cs
      WebThumbnailTests.cs
      WebmOverlayAnimationTests.cs
      X7EditorSoundStagingTests.cs
      XGeneratedHardwareBenchmarkTests.cs
      XiGalleryIdentityArtworkTests.cs
      XiGodotMatrixTests.cs
      XiGodotNativeTimingTests.cs
      XiHookStockReference.cs
      XiLiveAvSyncTests.cs
      XiObsHookFocusTests.cs
      XiStockObsReference.cs
  tools/
    native-e2e/
      AcceptanceScenarios.cs
      C18ServiceRunner.cs
      CandidatePin.cs
      CapturedClipProbe.cs
      ConcurrentProbe.cs
      EditorV3Probe.cs
      Framework.cs
      LibraryHandsOnProbe.cs
      OwnedGpuTrace.cs
      OwnedWindowCaptureAdapter.cs
      OwnedWindowCaptureAdapter.md
      OwnedWindowCaptureAdapterLifetime.cs
      OwnedWindowCaptureAdapterTests.cs
      PerformanceProbe.cs
      ProcessTrace.cs
      Program.cs
      QuietBenchmark.cs
      README-ACCEPTANCE.md
      README-RELEASE-PACKAGE-AUDIT.md
      RequirementProbes.cs
      RuntimeAdmission.cs
      SemanticAgentPlan.cs
      SettingsAcceptance.cs
      SyntheticCaptureFixture.cs
      acceptance_registry.json
      audit_skips.py
      c18-harness/
        Program.cs
        ServiceCases.cs
      candidate-default.json
      candidate_pin.py
      hands_on_registry.json
      inspect_capture_trace.py
      motion_media_oracle.py
      owner_coverage.py
      package_candidate.py
      package_containment.py
      package_overlay.py
      packages.lock.json
      performance_report.py
      quiet-tests/
        Program.cs
        README.md
      reconcile_acceptance.py
      release_package_audit.py
      reviewed_candidate.py
      run_c18_services.py
      run_e2e.py
      stage_matched_fixture.py
      test_acceptance_registry.py
      test_capture_trace_coverage.py
      test_hands_on_contracts.py
      test_matched_fixture.py
      test_overlay_package.py
      test_parallel_contracts.py
      test_performance_resources.py
      test_qa_contracts.py
      test_quiet_benchmark.py
      test_recording_pattern.py
      test_release_package_audit.py
      test_reviewed_regression.py
      test_update_preview_contract.py
      test_wave9_c18_contracts.py
      test_wave9_media_contracts.py
      verify_backend.py
      verify_c18_services.py
      verify_concurrent.py
      verify_editor_v3.py
      verify_library_h5.py
      verify_offscreen_h5.py
      verify_probes.py
      verify_recording_pattern.py
      verify_visible_video.py
    recording-qualification/
      capture_session_contract.py
      test_capture_session_contract.py
```

---

## Public API Surface

**AGENTS.md**
- `# Muninn — repository instructions`

**BUILD.md**
- `# Building Muninn`

**CONTRIBUTING.md**
- `# Contributing to Muninn`

**INDEX.md**
- `# Codebase Index: integration-unqualified`

**PRIVACY.md**
- `# Privacy`

**PUBLICATION-REVIEW.md**
- `# Publication checklist ? draft, not approval`

**README.md**
- `# Muninn`

**SECURITY.md**
- `# Security`

**THIRD-PARTY-NOTICES.md**
- `# Third-party notices`

**packaging\AppxManifest.xml**
- `<Package>`
- `<Identity>`
- `<Properties>`
- `<DisplayName>`
- `<PublisherDisplayName>`
- `<Logo>`
- `<Resources>`
- `<Dependencies>`
- `<Capabilities>`
- `<Applications>`

**scripts\obs-runtime-32.2.2.json**
- `"version": "32.2.2"`
- `"platform": "win-x64"`
- `"archive": "OBS-Studio-32.2.2-Windows-x64.zip"`
- `"archiveSha256": "4d6e40e3ab155f56b30de517380566a206d74b63cdf5ad49aa596924768f97e1"`
- `"files": [`

**scripts\obs-runtime-33.0.3.json**
- `"version":  "33.0.3"`
- `"platform":  "win-x64"`
- `"archive":  "OBS-Studio-33.0.3-Windows-x64.zip"`
- `"archiveSha256":  "18a68c325adbda6f6082d5281021a8d1e35a6432842800618e8690b71925c107"`
- `"files":  [`

**src\Muninn.Web\index.html**
- `<head>`
- `title: Muninn`
- `<body>`
- `<script>`

**src\Muninn.Web\package-lock.json**
- `"name": "muninn-web"`
- `"version": "0.0.1"`
- `"lockfileVersion": 3`
- `"requires": true`
- `"packages": {`

**src\Muninn.Web\package.json**
- `"version":  "0.0.1"`
- `"name":  "muninn-web"`
- `"scripts":  {`
- `"devDependencies":  {`
- `"type":  "module"`
- `"dependencies":  {`
- `"private":  true`

**src\Muninn.Web\scripts\tests\support.mjs**
- `async function createLoader()`
- `const flush = async (turns = 5) =>`
- `function fakePort()`
- `const recording = (over =`
- `const settings = (over =`
- `const snapshot = (over =`
- `const clip = (over =`
- `const page = (over =`
- `function autoRespond(port, handlers =`

**src\Muninn.Web\src\App.tsx**
- `function App(`

**src\Muninn.Web\src\bridge\client.ts**
- `interface MessagePortLike`
- `interface RequestOptions`
- `interface BridgeClient`
- `interface ClientOptions`
- `function createBridgeClient(port: MessagePortLike | null, options: ClientOptions =`
- `function hostPort(scope: unknown = globalThis): MessagePortLike | null`

**src\Muninn.Web\src\bridge\errors.ts**
- `type ClientErrorCode = | 'transport_unavailable' | 'unsupported' | 'invalid_request' | 'request_too_large' | 'too_many_requests' | 'send_failed' | 'invalid_response' | 'timeout' | 'cancelled' | 'disposed'`
- `interface ErrorInfo`
- `class BridgeError extends Error`
- `function toErrorInfo(error: unknown): ErrorInfo`

**src\Muninn.Web\src\bridge\schema.ts**
- `class SchemaError extends Error`
- `const ID_PATTERN = /^[A-Za-z0-9_-]`
- `function isRecord(value: unknown): value is Record<string, unknown>`
- `function scopedThumbnailUrl(value: string): string | null`
- `function parseResult<M extends Method>(method: M, value: unknown): MethodMap[M]['result']`
- `function parseResponse(value: unknown): BridgeResponse`
- `function parseEvent(value: unknown): BridgeEvent`
- `function parseParams(method: string, value: unknown): object`

**src\Muninn.Web\src\bridge\types.ts**
- `const PROTOCOL_VERSION = 1`
- `const MAX_REQUEST_BYTES = 64 * 1024`
- `const MAX_QUERY_LENGTH = 128`
- `const MAX_PAGE_LIMIT = 100`
- `const RECORDING_MODES = [ 'off', 'armed', 'gameTriggered', 'manualDesktop', 'unavailable', 'recovering', 'companion', ] as const`
- `type RecordingMode = (typeof RECORDING_MODES)[number]`
- `const OVERLAP_MODES = ['Separate', 'ExtendPrevious', 'CombineAfterRecording'] as const`
- `type OverlapMode = (typeof OVERLAP_MODES)[number]`
- `type SortOrder = 'newest' | 'oldest'`
- `interface RecordingState`
- `interface SettingsState`
- `interface Game`
- `interface GamesState`
- `interface LibraryFacet`
- `interface LibraryFolder extends LibraryFacet`
- `type LibraryFilter = 'all' | 'combined' | 'game' | 'tag' | 'folder'`
- `interface LibrarySummary`
- `interface AppSnapshot`
- `interface Clip`
- `interface LibraryPage`
- `interface LibraryPageParams`
- `type EmptyObject = Record<string, never>`
- `const PLAYBACK_STATUSES = ['loading', 'ready', 'ended', 'error'] as const`
- `type PlaybackStatus = (typeof PLAYBACK_STATUSES)[number]`
- `const PLAYBACK_ACTIONS = [ 'play', 'pause', 'seek', 'volume', 'mute', 'unmute', 'stepForward', 'stepBackward', ] as const`
- `type PlaybackAction = (typeof PLAYBACK_ACTIONS)[number]`
- `const PLAYBACK_SESSION_CAPABILITIES = [ 'playback.open', 'playback.state', 'playback.layout', 'playback.close', ] as const`
- `const PLAYBACK_COMMAND_CAPABILITY = 'playback.command'`
- `interface PlaybackState`
- `interface PlaybackLayout`
- `interface PlaybackIdParams`
- `type PlaybackLayoutParams = PlaybackIdParams & PlaybackLayout`
- `interface PlaybackCommandParams`
- `interface MediaRange`
- `interface EditCrop`
- `interface EditTrack`
- `interface EditSource`
- `interface EditSelection`
- `interface EditDraft`
- `interface ExportJob`
- `type SettingChange =`
- `interface ClipAnnotation`
- `type ReplacementItem =`
- `interface MethodMap`
- `type Method = keyof MethodMap`
- `type WindowMethod = 'window.minimize' | 'window.toggleMaximize' | 'window.close'`
- `const THUMBNAIL_CAPABILITY = 'media.thumbnail'`
- `type BridgeEvent = |`
- `type BridgeResponse = |`

**src\Muninn.Web\src\components\AnnotationPanel.tsx**
- `function AnnotationPanel(`

**src\Muninn.Web\src\components\CaptureMenu.tsx**
- `function CaptureMenu(`

**src\Muninn.Web\src\components\ClipCard.tsx**
- `function ClipCard(`

**src\Muninn.Web\src\components\ClipView.tsx**
- `function resolveClip(app: AppState, ui: UiState):`
- `function adjacentClip(items: readonly Clip[], id: string, direction: -1 | 1): Clip | null`
- `function ClipActions(`
- `function ClipView(`

**src\Muninn.Web\src\components\CropEditor.tsx**
- `function dragCrop(c:EditCrop, part:Part, dx:number, dy:number, width:number,height:number):EditCrop`
- `function CropEditor(`

**src\Muninn.Web\src\components\EditTimeline.tsx**
- `type DragPart = 'start' | 'end' | 'move'`
- `function dragRange(ranges: MediaRange[], index: number, part: DragPart, delta: number, duration: number, snap: number[], tolerance: number): MediaRange[]`
- `function EditTimeline(`

**src\Muninn.Web\src\components\EditorPanel.tsx**
- `const EDIT_EXPORT_FORM = 'muninn-edit-export'`
- `function initialSelection(id: string, source: EditSource): EditSelection`
- `function validSelection(source: EditSource, selection: EditSelection): boolean`
- `function EditorPanel(`
- `function EditorJobs(`

**src\Muninn.Web\src\components\Gallery.tsx**
- `function Gallery(props: GalleryProps)`

**src\Muninn.Web\src\components\Games.tsx**
- `function filterGames(items: readonly Game[], filter: GameFilter, query: string): Game[]`
- `function gameFilterCounts(items: readonly Game[]): Record<GameFilter, number>`
- `const MAX_GAME_ROWS = 200`
- `function Games(`

**src\Muninn.Web\src\components\Rail.tsx**
- `interface RailItem`
- `function railItems(lastEdit: UiState['lastEdit']): RailItem[]`
- `function Rail(`

**src\Muninn.Web\src\components\Settings.tsx**
- `function Settings(`

**src\Muninn.Web\src\components\Shell.tsx**
- `interface ShellProps`
- `function Shell(`

**src\Muninn.Web\src\components\Sidebar.tsx**
- `function Sidebar(props: SidebarProps)`

**src\Muninn.Web\src\components\TitleBar.tsx**
- `function TitleBar(props: TitleBarProps)`

**src\Muninn.Web\src\components\common.tsx**
- `type Commands = Pick< AppStore, 'refresh' | 'setQuery' | 'setSort' | 'setFavorite' | 'setLibraryFilter' | 'importClip' | 'setOffset' | 'windowCommand' | 'dismissNotices' | 'updateSetting' | 'readAnnotation' | 'saveAnnotation' >`
- `type UpdateUi = (patch: UiPatch) => void`
- `function Icon(`
- `function UnavailableButton(`
- `function Estate(`
- `function Banner(`
- `function Thumbnail(`

**src\Muninn.Web\src\components\settingsCatalog.ts**
- `type LiveValue = |`
- `interface SettingsRow`
- `interface SettingsGroup`
- `interface SettingsSection`
- `const SETTINGS_SECTIONS: Record<SettingsSectionKey, SettingsSection> =`
- `type SettingsNavEntry = SettingsSectionKey | 'games'`
- `const SETTINGS_NAV:`
- `interface SettingsMatch`
- `function searchSettings(query: string): SettingsMatch[]`

**src\Muninn.Web\src\desktop.css**
- `html,body`
- `body`
- `.stage`
- `.stage .app,.stage .app.w-1100,.stage .app.w-900`
- `.stage>.proto`
- `html.poc-controls .stage>.proto`
- `html.poc-controls .stage .app`
- `.tb`
- `.tb button,.tb input,.tb select,.tb a,.tb .tsearch,.tb .cchip,.tb .cap-pop`
- `.edit-timeline`
- `.edit-timeline-tools`
- `.edit-track`
- `.edit-ruler`
- `.edit-ruler span`
- `.edit-ranges`
- `.edit-range`
- `.edit-range-body`
- `.edit-handle`
- `.edit-handle.in`
- `.edit-playhead`
- `.edit-timeline input[type=range]`
- `.edit-crop`
- `.edit-crop img`
- `.edit-crop-rect`
- `.edit-crop-body`
- `.edit-crop-handle`
- `.edit-crop-handle.nw`
- `.edit-crop-handle.sw`
- `.edit-filmstrip`
- `.edit-waveform`
- `.web-fullscreen .tb,.web-fullscreen .rail,.web-fullscreen .side,.web-fullscreen .cv-h,.web-fullscreen .qe-bottom,.web-fullscreen .side-r,.web-fullscreen .foot`
- `.app.t-dark,.app.t-onyx`
- `.app input[type=number],.app select,.app textarea,.app input[type=text]`
- `.app select option`
- `.app input:focus-visible,.app select:focus-visible,.app textarea:focus-visible`
- `.app input[type=range],.app input[type=checkbox]`
- `.live-editor`
- `.live-editor.live-advanced`
- `.live-export`
- `.edit-track`
- `.protocol-detail`
- `@media (max-height:650px){.live-editor.live-advanced{max-...`
- `.annotation-form`
- `.annotation-form label`
- `.annotation-tags`
- `.annotation-add input,.annotation-bookmark input[type=text]`
- `.annotation-form .panel-h`

**src\Muninn.Web\src\lib\format.ts**
- `function formatDuration(seconds: number | null): string`
- `function formatSize(bytes: number): string`
- `function formatTime(iso: string): string`
- `function formatDateTime(iso: string): string`
- `function dayLabel(iso: string, now: Date): string`
- `interface DayGroup`
- `function groupByDay(clips: readonly Clip[], now: Date): DayGroup[]`
- `function initial(name: string): string`
- `function swatch(name: string): string`
- `const OVERLAP_LABELS: Record<OverlapMode, string> =`

**src\Muninn.Web\src\lib\geometry.ts**
- `interface Box`
- `interface Viewport`
- `function hiddenLayout(viewport: Viewport): PlaybackLayout`
- `function computeLayout(box: Box, viewport: Viewport, clips: readonly Box[] = []): PlaybackLayout`

**src\Muninn.Web\src\lib\presentation.ts**
- `type WidthClass = '' | 'w-1100' | 'w-900'`
- `type ThemeName = 'dark' | 'light' | 'onyx'`
- `function widthClass(width: number): WidthClass`
- `function themeName(theme: string | null | undefined): ThemeName`
- `function appClass(width: number, theme: string | null | undefined, ui: UiState): string`
- `function gridColumns(width: number, size: ThumbSize, dense: boolean, sideShown: boolean): number`
- `interface CaptureStatus`
- `function captureStatus(recording: RecordingState | null): CaptureStatus`

**src\Muninn.Web\src\lib\shortcuts.ts**
- `interface KeyInput`
- `interface TransportShortcut`
- `function resolveTransportShortcut(input: KeyInput, ui: UiState, media: PlaybackState, repeat = false): TransportShortcut[] | null`
- `type ShortcutAction =`
- `function resolveShortcut(input: KeyInput, ui: UiState): ShortcutAction | null`

**src\Muninn.Web\src\lib\surface.ts**
- `function bindSurface( element: HTMLElement, send: (layout: PlaybackLayout) => void, blocked: boolean, view: Window & typeof globalThis = window, ): () => void`

**src\Muninn.Web\src\lib\unavailable.ts**
- `const UNAVAILABLE =`

**src\Muninn.Web\src\muninn-v2.css**
- `html,body`
- `body`
- `button,input,select`
- `button`
- `.disp`
- `.t-dark`
- `.t-light`
- `.t-onyx`
- `.a-violet`
- `.a-blue`
- `.a-teal`
- `.a-rose`
- `.app`
- `.app.dense`
- `.stage`
- `.proto`
- `.proto b`
- `.proto .grp`
- `.pseg`
- `.pseg button`
- `.pseg button:hover`
- `.pseg button.on`
- `.proto a`
- `.proto a:hover`
- `.legend-ann`
- `.app`
- `.app.w-1100`
- `.app.w-900`
- `.app.rm *,.app.rm *::before,.app.rm *::after`
- `@media (prefers-reduced-motion: reduce){.app *,.app *::be...`
- `.app ::-webkit-scrollbar`
- `.app ::-webkit-scrollbar-thumb`
- `.app ::-webkit-scrollbar-track`
- `.grow`
- `.sub`
- `.muted`
- `.mono,.tc`
- `.tnum`
- `.hide`
- `.ann`
- `.show-ann .ann`
- `.ann.planned`
- `.t-light .ann.planned`
- `.tb`
- `.brand`
- `.logo`
- `.tsearch`
- `.tsearch:hover`
- `.tsearch:focus-within`
- `.tsearch input`
- `.tsearch input::placeholder`
- `.tb-r`
- `.caps`
- `.cap`
- `.cap:hover`
- `.cap.x:hover`
- `.cchip`
- `.cchip:hover`
- `.cchip.st-error`
- `.cchip.st-paused`
- `.cchip .sep`
- `.cchip .camon`
- `.rdot`
- `.rdot.off`
- `.rdot.filling`
- `.rdot.ready`
- `.rdot.saving`
- `.rdot.paused`
- `.rdot.error`
- `@keyframes spin{to{transform:rotate(360deg)}}`
- `.mini`
- `.mini span`
- `.btn`
- `.btn:hover`
- `.btn:active`
- `.btn.pri`
- `.btn.pri:hover`
- `.btn.ghost`
- `.btn.ghost:hover`
- `.btn.outline`
- `.btn.outline:hover`
- `.btn.sm`
- `.btn.lg`
- `.btn.icon`
- `.btn.sm.icon`
- `.btn.full`
- `.btn.on`
- `.btn.danger`
- `.btn.danger:hover`
- `.btn[disabled]`
- `.btn .caret`
- `.split`
- `.split .btn:first-child`
- `.split .btn:last-child`
- `.kbd`
- `.kbd.on-acc`
- `.kbd.lg`
- `.seg`
- `.seg button`
- `.seg button:hover`
- `.seg button.on`
- `.t-light .seg button.on`
- `.seg.full`
- `.sw`
- `.sw::after`
- `.sw:hover`
- `.sw.on`
- `.sw.on::after`
- `.sw[disabled]`
- `.field`
- `.field:hover`
- `.field:focus`
- `.field::placeholder`
- `.dd`
- `.dd:hover`
- `.dd .ic`
- `.cb`
- `.cb.on,.cb.part`
- `.cb-btn`
- `.chip`
- `button.chip:hover`
- `.chip.on`
- `.chip.sm`
- `.pill`
- `.pill.ok`
- `.pill.warn`
- `.pill.err`
- `.pill.mute`
- `.pill.acc`
- `input[type=range]`
- `input[type=range]::-webkit-slider-runnable-track`
- `input[type=range]::-webkit-slider-thumb`
- `input[type=range]:focus-visible`
- `.vsep`
- `.body`
- `.rail`
- `.rail-i`
- `.rail-i .ic`
- `.rail-i:hover`
- `.rail-i.on`
- `.rail-i.on::before`
- `.rail-b`
- `.rail-sp`
- `.side`
- `.side-scroll`
- `.side-top`
- `.side-top .t`
- `.sec-t`
- `.sec-t:hover`
- `.sec-t .ic`
- `.sec-t .add`
- `.sec-t:hover .add,.sec-t .add:focus-visible`
- `.si`
- `.dense .si`
- `.si:hover`
- `.si.on`
- `.si .ic`
- `.si.on .ic`
- `.si .n`
- `.gsw`
- `.gsw.sm`
- `.tagcloud`
- `.side-foot`
- `.meter`
- `.meter i`
- `.content`
- `.content.round`
- `.hdr`
- `.htitle`
- `.hsub`
- `.drawer-btn`
- `.w-1100 .drawer-btn,.w-900 .drawer-btn`
- `.w-1100 .side.collapsible,.w-900 .side.collapsible`
- `.side.drawer`
- `.w-900`
- `.w-900 .rail-i span.lab`
- `.w-900 .rail-i`
- `.w-900 .brand`
- `.w-900 .brand .name`
- `.w-1100 .brand,.w-900 .brand`
- `.w-900 .tsearch .kbd,.w-900 .hide-900`
- `.w-1100 .hide-1100`
- `.w-900 .cchip .lab`
- `.gscroll`
- `.dense .gscroll`
- `.day-h`
- `.day-h .t`
- `.day-h .m`
- `.day-h .cb-btn`
- `.day-h:hover .cb-btn,.selmode .day-h .cb-btn,.day-h .cb-btn:focus-visible`
- `.grid`
- `.dense .grid`
- `.cols-2`
- `.cols-3`
- `.cols-4`
- `.cols-5`
- `.cols-6`
- `.card`
- `.thumb`
- `.card:hover .thumb`
- `.card.sel .thumb`
- `.thumb:focus-visible`
- `.dur`
- `.badges`
- `.badge`
- `.b-new`
- `.b-dark`
- `.chk`
- `.card:hover .chk,.selmode .chk,.card.sel .chk,.chk:focus-visible`
- `.chk.on`
- `.tact`
- `.card:hover .tact,.tact:focus-within,.tact.keep`
- `.tbtn`
- `.tbtn:hover`
- `.tbtn.on`
- `.cmeta`
- `.cmeta .gico`
- `.cmeta .tx`
- `.ct`
- `.dense .ct`
- `.cm`
- `.ctags`
- `.dense .ctags`
- `.tagtxt`
- `.rn`
- `.hudm`
- `.hudm.tl`
- `.card:hover .hudm.tl,.card:hover .hudm.tr,.selmode .hudm.tl,.card.sel .hudm.tl`
- `.banner`
- `.banner b`
- `.banner .bi`
- `.banner .bi.warn`
- `.banner .bi.err`
- `.banner .prog`
- `.banner .prog i`
- `.selbar`
- `.selbar .cnt`
- `@keyframes rise{from{transform:translate(-50%,8px);opacity:0}...`
- `.skel`
- `.skel-l`
- `.skel-l.s`
- `.estate`
- `.estate .ei`
- `.estate .ei.err`
- `.estate h3`
- `.estate p`
- `.estate .acts`
- `.howto`
- `.catch`
- `.menu`
- `.t-light .menu`
- `.mi`
- `.mi:hover,.mi:focus-visible`
- `.t-light .mi:hover`
- `.mi .k`
- `.mi .d`
- `.mi.tall`
- `.mi.tall .ic`
- `.mi.danger`
- `.mi .ic`
- `.mi.danger .ic`
- `.msep`
- `.mlab`
- `.mi-wrap`
- `.submenu`
- `.menu.flip .submenu`
- `.mi-wrap:hover>.submenu,.mi-wrap:focus-within>.submenu`
- `.pop`
- `.t-light .pop`
- `.cap-pop`
- `.w-900 .cap-pop`
- `.pop-h`
- `.pop-d`
- `.pop-a`
- `.kvs`
- `.kvs dt`
- `.toast`
- `.t-light .toast`
- `.toast .ic`
- `.cv-h`
- `.titlebtn`
- `.titlebtn:hover`
- `.titlebtn .ic`
- `.titlebtn:hover .ic`
- `.titlefield`
- `.ws`
- `.w-900 .ws button .wl`
- `.stagev`
- `.frame`
- `.frame.portrait`
- `.vbadge`
- `.vbadge i.sq`
- `.vbadge.r`
- `.hud`
- `.hud.tl`
- `.pipcam`
- `.crop-ov`
- `.crop-box`
- `.crop-box i`
- `.crop-lab`
- `.pl-body`
- `.pl-main`
- `.pctl`
- `.scrub`
- `.scrub .trk`
- `.scrub .fill`
- `.scrub .mk`
- `.scrub .knob`
- `.prow`
- `.pinfo`
- `.pinfo .ttl`
- `.side-r`
- `.w-1100 .side-r,.w-900 .side-r`
- `.panel-c`
- `.panel-h`
- `.qlist`
- `.qi`
- `.qi:hover`
- `.qi.on`
- `.qi .scn`
- `.qi .ct`
- `.qi .dur`
- `.dl`
- `.dl dt`
- `.qe-bottom`
- `.trim`
- `.trim .film`
- `.trim .film .scn`
- `.trim .dim`
- `.t-light .trim .dim`
- `.trim .sel`
- `.trim .hh`
- `.trim .hh::after`
- `.trim .hh.l`
- `.trim .hh.r`
- `.trim .ph`
- `.trim .ph::before`
- `.trim .seg2`
- `.trim .seg2 b`
- `.qe-row`
- `.tbox`
- `.tbox b`
- `.mixer`
- `.mx`
- `.mx .mb`
- `.mx .mb:hover`
- `.mx .nm`
- `.mx input`
- `.mx.off .nm`
- `.w-1100 .mx input`
- `.w-900 .mx input,.w-900 .mx .nm`
- `.qe-acts`
- `.adv`
- `.adv-top`
- `.adv-top .stagev`
- `.adv-tp`
- `.insp`
- `.t-light .insp`
- `.w-1100 .insp`
- `.w-900 .insp`
- `.insp-tabs`
- `.insp-tabs button`
- `.insp-tabs button:hover`
- `.insp-tabs button.on`
- `.insp-b`
- `.ig`
- `.ig-h`
- `.frow`
- `.frow .v`
- `.numf`
- `.opt`
- `.t-light .opt`
- `.opt:hover`
- `.opt.on`
- `.opt b`
- `.opt span.d`
- `.rd`
- `.opt.on .rd`
- `.est`
- `.est b`
- `.aspect`
- `.asp`
- `.asp:hover`
- `.asp.on`
- `.asp i`
- `.tl`
- `.t-light .tl`
- `.tl-bar`
- `.rchip`
- `.rchip.on`
- `.rchip button`
- `.rchip .x`
- `.rchip .x:hover`
- `.rl`
- `.hint`
- `.w-1100 .hint,.w-900 .hint`
- `.tl-rows`
- `.row`
- `.dense .row`
- `.row.ruler-row`
- `.row.rg-row`
- `.row.v-row`
- `.dense .row.v-row`
- `.rh`
- `.w-900 .rh`
- `.w-900 .rh .tvol,.w-900 .rh .db`
- `.rh .tname`
- `.rh .tname small`
- `.ms`
- `.ms:hover`
- `.ms.m.on`
- `.ms.s.on`
- `.tvol`
- `.db`
- `.lane`
- `.ruler`
- `.tk`
- `.tk.maj`
- `.tk b`
- `.blk`
- `.blk.video`
- `.blk.video .scn`
- `.blk.audio`
- `.blk .lab`
- `.wave`
- `.wave i`
- `.blk.audio.muted`
- `.blk.cam`
- `.rg`
- `.rg .hd`
- `.rg .hd-l`
- `.rg .len`
- `.ov`
- `.w-900 .ov`
- `.gapx`
- `.t-light .gapx`
- `.rcol`
- `.ph`
- `.ph::before`
- `.gm-wrap`
- `.gm-list`
- `.gm-sec`
- `.appcard`
- `.appico`
- `.disc-row`
- `.gtable`
- `.gtr`
- `.dense .gtr`
- `.gtr:hover`
- `.gtr.on`
- `.gtr.head`
- `.gtr.head:hover`
- `.w-900 .gtr`
- `.w-900 .gtr .c3,.w-900 .gtr .c4`
- `.gm-detail`
- `.w-900 .gm-detail`
- `.set-scroll`
- `.set-inner`
- `.crumbs`
- `.ptitle`
- `.pdesc`
- `.glabel`
- `.glabel:first-of-type`
- `.cardset`
- `.t-light .cardset`
- `.srow`
- `.dense .srow`
- `.srow.kid`
- `.t-light .srow.kid`
- `.srow .si-ic`
- `.t-light .srow .si-ic`
- `.srow .tx`
- `.srow .lb`
- `.srow .ds`
- `.ctl`
- `.swl`
- `.disc`
- `.disc:hover`
- `.disc .tx`
- `.disc .ic.chev`
- `.disc.open .ic.chev`
- `.xbody`
- `.t-light .xbody`
- `.xbody .srow`
- `.cblock`
- `.tiles`
- `.tile`
- `.t-light .tile`
- `.tile:hover`
- `.tile.on`
- `.tile b`
- `.tile span`
- `.tile .rec`
- `.thm`
- `.thm-t`
- `.thm-t .pv`
- `.thm-t.on .pv`
- `.thm-t.on`
- `.thm-t .pv i`
- `.dispgrid`
- `.dispc`
- `.t-light .dispc`
- `.dispc.on`
- `.dispc .mon`
- `.dispc .mon i`
- `.srcrow`
- `.srcico`
- `.lvl`
- `.lvl i`
- `.lvl i.dim`
- `.hk`
- `.hk.set`
- `.hk.listen`
- `.callout`
- `.callout .ic`
- `.callout.warn .ic`
- `.campv`
- `.campv .mock`
- `.place`
- `.place button`
- `.place button.on`
- `.place button:disabled`
- `.searchres`
- `.scrim`
- `.dlg`
- `.dlg-h`
- `.dlg-h h2`
- `.dlg-h p`
- `.dlg-b`
- `.dlg-f`
- `.ob`
- `.ob-prog`
- `.ob-prog i`
- `.ob-prog i.on`
- `.ob-step`
- `.ob h2`
- `.ob .lead`
- `.choice`
- `.bigkey`
- `.bigkey .keys`
- `.bigkey .kbd`
- `.cmb-lanes`
- `.cl`
- `.cl .scn`
- `.cl .trk`
- `.cl .sg`
- `.cl .sg.uniq`
- `.cl .sg.shared`
- `.cl .sg.nomatch`
- `.cl .sg.res`
- `.cl.dis`
- `.axis`
- `.axis .ax`
- `.kgrid`
- `.krow`
- `.krow span:last-child`
- `.legend`
- `.legend span`
- `.legend i`
- `.scn`
- `.scn::before,.scn::after`
- `.s-neon`
- `.s-neon::before`
- `.s-neon::after`
- `.s-race`
- `.s-race::before`
- `.s-race::after`
- `.s-forest`
- `.s-forest::before`
- `.s-forest::after`
- `.s-snow`
- `.s-snow::before`
- `.s-snow::after`
- `.s-space`
- `.s-space::before`
- `.s-space::after`
- `.s-dungeon`
- `.s-dungeon::before`
- `.s-dungeon::after`
- `.s-tide`
- `.s-tide::before`
- `.s-tide::after`
- `.s-cam`
- `.ic`
- `.ic-12`
- `.ic-grid`
- `.ic-play`
- `.ic-pause`
- `.ic-scissors`
- `.ic-gear`
- `.ic-search`
- `.ic-star`
- `.ic-starf`
- `.ic-check`
- `.ic-folder`
- `.ic-tag`
- `.ic-more`
- `.ic-chevd`
- `.ic-chevr`
- `.ic-chevl`
- `.ic-back`
- `.ic-undo`
- `.ic-redo`
- `.ic-skipstart`
- `.ic-skipend`
- `.ic-volume`
- `.ic-loop`
- `.ic-expand`
- `.ic-export`
- `.ic-share`
- `.ic-trash`
- `.ic-plus`
- `.ic-x`
- `.ic-kbd`
- `.ic-layers`
- `.ic-crop`
- `.ic-sidebar`
- `.ic-mic`
- `.ic-monitor`
- `.ic-pad`
- `.ic-bell`
- `.ic-palette`
- `.ic-drive`
- `.ic-code`
- `.ic-wave`
- `.ic-sliders`
- `.ic-info`
- `.ic-warn`
- `.ic-raven`
- `.ic-film`
- `.ic-clock`
- `.ic-select`
- `.ic-sort`
- `.ic-edit`
- `.ic-copy`
- `.ic-replace`
- `.ic-restore`
- `.ic-filter`
- `.ic-min`
- `.ic-max`
- `.ic-close`
- `.ic-bolt`
- `.ic-target`
- `.ic-mute`
- `.ic-camera`
- `.ic-display`
- `.ic-headset`
- `.ic-music`
- `.ic-refresh`
- `.ic-import`
- `.ic-help`
- `.ic-sparkle`
- `.ic-shield`
- `.ic-lock`
- `.ic-eye`
- `.ic-pip`
- `.ic-aspect`
- `.ic-menu`
- `.ic-folderplus`
- `.ic-project`
- `.ic-session`
- `.ic-checkc`
- `.ic-alert`
- `.ic-open`
- `.ic-split`
- `.ic-magnet`
- `.ic-zoomin`
- `.ic-zoomout`
- `.ic-sun`
- `.ic-store`
- `.ic-save`
- `.ic-chevu`
- `.ic-dot`
- `.menu.wide`

**src\Muninn.Web\src\state\draftWrites.ts**
- `const draftKey=(s:EditSelection)=>JSON.stringify([s.ranges,s.crop,s.tracks])`
- `function createDraftWrites(save:(s:EditSelection,r:string|null,p:number)=>Promise<EditDraft>)`

**src\Muninn.Web\src\state\editor.ts**
- `interface EditorApi`
- `function createEditorApi(client: BridgeClient): EditorApi`

**src\Muninn.Web\src\state\playback.ts**
- `const MIN_POLL_MS = 250`
- `type PlaybackPhase = 'idle' | 'opening' | 'active' | 'failed'`
- `interface PlaybackView`
- `interface PlaybackController`
- `interface PlaybackTimers`
- `interface PlaybackOptions`
- `const IDLE_PLAYBACK: PlaybackView =`
- `function playbackSupported(capabilities: readonly string[]): boolean`
- `function createPlaybackController( client: BridgeClient, can: (capability: string) => boolean, options: PlaybackOptions =`

**src\Muninn.Web\src\state\store.ts**
- `const PAGE_SIZE = 60`
- `type Connection = 'connecting' | 'ready' | 'unavailable' | 'error'`
- `type PageStatus = 'idle' | 'loading' | 'ready' | 'error' | 'unsupported'`
- `interface LibraryView`
- `interface PageState`
- `interface AppState`
- `interface AppStore`
- `interface StoreOptions`
- `function clampQuery(query: string): string`
- `function initialState(): AppState`
- `function createAppStore(client: BridgeClient, options: StoreOptions =`

**src\Muninn.Web\src\state\ui.ts**
- `type Screen = 'clips' | 'player' | 'quick' | 'adv' | 'games' | 'settings'`
- `type ThumbSize = 's' | 'm' | 'l'`
- `type GameFilter = 'all' | 'on' | 'off' | 'unknown'`
- `type SettingsSectionKey = | 'recording' | 'quality' | 'capture' | 'audio' | 'camera' | 'hotkeys' | 'notifications' | 'storage' | 'sharing' | 'general' | 'appearance' | 'diagnostics'`
- `interface UiState`
- `const initialUi: UiState =`
- `type UiPatch = Partial<UiState>`
- `function uiReducer(state: UiState, patch: UiPatch): UiState`

**src\Muninn.Web\tsconfig.json**
- `"include":  [`
- `"compilerOptions":  {`

**src\QuickClip\App.Update.cs**
- `namespace QuickClip`
- `class App`

**src\QuickClip\App.xaml.cs**
- `namespace QuickClip`
- `class App`

**src\QuickClip\AppProfile.cs**
- `namespace QuickClip`
- `class AppProfile`

**src\QuickClip\AppSettings.cs**
- `namespace QuickClip`
- `enum ReplayOverlapMode`
- `class AppSettings`
- `class ReplayOverlapModeConverter`
- `class AutomaticObsFallbackConverter`

**src\QuickClip\AudioTrack.cs**
- `namespace QuickClip`
- `class AudioTrack`

**src\QuickClip\ClipSharing.cs**
- `namespace QuickClip`
- `class ClipSharing`
- `class ClipboardRequests`

**src\QuickClip\Controls\AnimatedReveal.cs**
- `namespace QuickClip.Controls`
- `class AnimatedReveal`

**src\QuickClip\Controls\AppVolumeControl.xaml.cs**
- `namespace QuickClip.Controls`
- `class AppVolumeControl`

**src\QuickClip\Controls\CropController.cs**
- `namespace QuickClip.Controls`
- `class CropController`
- `enum Handle`

**src\QuickClip\Controls\FullscreenPopup.cs**
- `namespace QuickClip.Controls`
- `class FullscreenPopup`

**src\QuickClip\Controls\RecordingAreaPreview.cs**
- `namespace QuickClip.Controls`
- `class RecordingAreaPreview`

**src\QuickClip\Controls\ResponsiveCards.cs**
- `namespace QuickClip.Controls`
- `class ResponsiveCards`

**src\QuickClip\Controls\SeekMarkerOverlay.cs**
- `namespace QuickClip.Controls`
- `class SeekMarkerOverlay`

**src\QuickClip\Controls\SwitchVisual.cs**
- `namespace QuickClip.Controls`
- `class SwitchVisual`

**src\QuickClip\Controls\TimelineBar.cs**
- `namespace QuickClip.Controls`
- `class TimelineBar`
- `enum Drag`

**src\QuickClip\Controls\TimelineState.cs**
- `namespace QuickClip.Controls`
- `class TimelineState`

**src\QuickClip\Controls\VideoHost.cs**
- `namespace QuickClip.Controls`
- `class VideoHost`
- `struct WNDCLASSEX`
- `struct POINT`
- `struct RECT`

**src\QuickClip\Controls\WaveformLane.cs**
- `namespace QuickClip.Controls`
- `class WaveformSeekEventArgs`
- `class WaveformLane`

**src\QuickClip\Diagnostics\DevelopmentDiagnostics.cs**
- `namespace QuickClip`
- `class DevelopmentDiagnostics`
- `enum DiagnosticOperationResult`
- `class DiagnosticOperation`
- `class DispatcherProbe`

**src\QuickClip\Diagnostics\DiagnosticBuffer.cs**
- `namespace QuickClip`
- `enum DiagnosticCategory`
- `enum DiagnosticSeverity`
- `class DiagnosticBuffer`
- `class Session`

**src\QuickClip\Diagnostics\DiagnosticSession.cs**
- `namespace QuickClip`
- `class DiagnosticSession`
- `class DiagnosticProcessIo`
- `struct Counters`

**src\QuickClip\Diagnostics\LiveResourceSampler.cs**
- `namespace QuickClip`
- `class LiveOwnedProcesses`
- `class Lease`
- `class LiveResourceSampler`
- `struct ProcessMemoryCountersEx2`

**src\QuickClip\Diagnostics\Log.cs**
- `namespace QuickClip`
- `class Log`
- `class Failures`

**src\QuickClip\Diagnostics\ObsHostMemorySample.cs**
- `namespace QuickClip`
- `enum ObsHostMemoryState`
- `interface IObsHostMemorySource`
- `class ObsHostMemoryDiagnostics`
- `class Registration`
- `class ObsHostMemoryReader`
- `struct ProcessMemoryCountersEx`

**src\QuickClip\Diagnostics\ProcessMemorySample.cs**
- `namespace QuickClip`

**src\QuickClip\DiscordPlaceholderImage.cs**
- `namespace QuickClip`
- `class DiscordPlaceholderImage`

**src\QuickClip\Discovery\BattleNetAgentDatabase.cs**
- `namespace QuickClip.Discovery`
- `class BattleNetAgentDatabase`
- `struct WireFields`

**src\QuickClip\Discovery\CatalogClaims.cs**
- `namespace QuickClip.Discovery`
- `class CatalogClaims`

**src\QuickClip\Discovery\CatalogPaths.cs**
- `namespace QuickClip.Discovery`
- `class CatalogPaths`

**src\QuickClip\Discovery\EpicManifestParser.cs**
- `namespace QuickClip.Discovery`
- `class EpicManifestParser`

**src\QuickClip\Discovery\GameCatalogIndex.cs**
- `namespace QuickClip.Discovery`
- `enum CatalogMatchKind`
- `class GameCatalogIndex`

**src\QuickClip\Discovery\GameCatalogModels.cs**
- `namespace QuickClip.Discovery`
- `enum CatalogSource`
- `enum CatalogConfidence`
- `enum CatalogInclusion`
- `enum AppClassification`
- `enum CatalogActivation`
- `enum CatalogCapturePreference`
- `enum CatalogIssueKind`

**src\QuickClip\Discovery\GameCatalogRefresh.cs**
- `namespace QuickClip.Discovery`
- `class GameCatalogRefresh`

**src\QuickClip\Discovery\GameCatalogService.cs**
- `namespace QuickClip.Discovery`
- `class GameCatalogService`
- `class Scan`
- `class Candidate`

**src\QuickClip\Discovery\GameCatalogSettings.cs**
- `namespace QuickClip.Discovery`
- `class GameCatalogIndexCache`
- `class GameCatalogRuntime`

**src\QuickClip\Discovery\GameDiscoveryCoordinator.cs**
- `namespace QuickClip.Discovery`
- `class GameDiscoveryCoordinator`
- `class Work`

**src\QuickClip\Discovery\GameProfileStore.cs**
- `namespace QuickClip.Discovery`
- `enum GameProfileLoadStatus`
- `class GameProfileStore`

**src\QuickClip\Discovery\GameRecordingPolicy.cs**
- `namespace QuickClip.Discovery`
- `enum GameCaptureSource`
- `enum GameCaptureFallback`
- `enum GameRecordingCodec`
- `enum GameRateControl`

**src\QuickClip\Discovery\GameRecordingPreset.cs**
- `namespace QuickClip.Discovery`

**src\QuickClip\Discovery\GogRegistry.cs**
- `namespace QuickClip.Discovery`
- `class GogRegistry`

**src\QuickClip\Discovery\LauncherDiscovery.cs**
- `namespace QuickClip.Discovery`
- `class GameCatalogService`
- `class Scan`

**src\QuickClip\Discovery\LocalLaunchers.cs**
- `namespace QuickClip.Discovery`
- `class LocalLaunchers`

**src\QuickClip\Discovery\ManualGameInput.cs**
- `namespace QuickClip.Discovery`
- `class ManualGameInput`
- `interface IShellLink`

**src\QuickClip\Discovery\RecordingProfileSelection.cs**
- `namespace QuickClip.Discovery`
- `enum RecordingProfileRowKind`
- `class RecordingProfileSelection`

**src\QuickClip\Discovery\SharedGameOwnership.cs**
- `namespace QuickClip.Discovery`
- `class SharedGameOwnership`

**src\QuickClip\Discovery\SteamManifestParser.cs**
- `namespace QuickClip.Discovery`
- `class SteamManifestParser`
- `class Reader`

**src\QuickClip\Discovery\StoreDiscoveryPreferences.cs**
- `namespace QuickClip.Discovery`
- `class StoreDiscoveryPreferences`

**src\QuickClip\Gallery\ClipAnnotationActions.cs**
- `namespace QuickClip.Gallery`
- `interface IClipAnnotationActions`
- `class LegacyClipAnnotationActions`
- `class AnnotationEditException`
- `class ClipTagChoices`

**src\QuickClip\Gallery\ClipDeletion.cs**
- `namespace QuickClip.Gallery`
- `class ClipDeletion`

**src\QuickClip\Gallery\ClipDetails.cs**
- `namespace QuickClip.Gallery`
- `class ClipDetailsStore`

**src\QuickClip\Gallery\ClipLibrary.cs**
- `namespace QuickClip.Gallery`
- `class ClipItem`
- `class TimeAgo`
- `class ClipLibrary`
- `class Mp4Info`
- `class ThumbnailCache`

**src\QuickClip\Gallery\ClipNaming.cs**
- `namespace QuickClip.Gallery`
- `class ClipNaming`

**src\QuickClip\Gallery\GalleryClipFilter.cs**
- `namespace QuickClip.Gallery`

**src\QuickClip\Gallery\GalleryCollectionFolder.cs**
- `namespace QuickClip.Gallery`

**src\QuickClip\Gallery\GalleryDayFeed.cs**
- `namespace QuickClip.Gallery`
- `class GalleryDayHeader`
- `class GalleryDayFeed`

**src\QuickClip\Gallery\GalleryDiskFolders.cs**
- `namespace QuickClip.Gallery`
- `class GalleryDiskFolders`

**src\QuickClip\Gallery\GalleryFolderSort.cs**
- `class GalleryFolderSort`

**src\QuickClip\Gallery\ProjectMemberRecovery.cs**
- `namespace QuickClip.Gallery`
- `class ProjectMemberRecovery`
- `enum Boundary`

**src\QuickClip\Gallery\ProjectMetadataWrite.cs**
- `namespace QuickClip.Gallery`
- `class ProjectMetadataWrite`

**src\QuickClip\Gallery\ProjectWorkspace.cs**
- `namespace QuickClip.Gallery`
- `class ProjectWorkspace`

**src\QuickClip\Gallery\Projects.cs**
- `namespace QuickClip.Gallery`
- `class Project`
- `class ProjectLibrary`

**src\QuickClip\InterfaceScale.cs**
- `namespace QuickClip`

**src\QuickClip\Library\BetaDiskUsage.cs**
- `namespace QuickClip.Library`

**src\QuickClip\Library\ClipEditDraft.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\EditorRecovery.cs**
- `namespace QuickClip.Library`

**src\QuickClip\Library\ExcludedFolders.cs**
- `namespace QuickClip.Library`
- `class ExcludedFolders`

**src\QuickClip\Library\GalleryReadScope.cs**
- `namespace QuickClip.Library`
- `class GalleryReadScope`

**src\QuickClip\Library\GameOrganizationSelection.cs**
- `namespace QuickClip.Library`

**src\QuickClip\Library\LibraryAnnotations.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryCollectionAssignment.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryCollectionManagement.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryCollections.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryDatabase.cs**
- `namespace QuickClip.Library`
- `class LibraryDatabase`

**src\QuickClip\Library\LibraryDiscoveredTitleFolders.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryFiles.cs**
- `namespace QuickClip.Library`
- `class LibraryFiles`
- `struct FileStandardInfo`
- `struct RenameInfoLayout`
- `struct NativeFileId`
- `class LegacyLibraryMetadata`

**src\QuickClip\Library\LibraryGallery.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryGameStatistics.cs**
- `namespace QuickClip.Library`

**src\QuickClip\Library\LibraryIndex.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryIndexActivity.cs**
- `namespace QuickClip.Library`
- `enum LibraryIndexOutcome`
- `class LibraryIndexActivity`

**src\QuickClip\Library\LibraryLabelConversion.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryModels.cs**
- `namespace QuickClip.Library`
- `enum MediaCategory`
- `enum ClipAvailability`
- `enum CaptureDateSource`
- `enum LegacyMetadataStatus`
- `enum BookmarkOrigin`
- `enum ClipSort`
- `class LibraryConflictException`

**src\QuickClip\Library\LibraryNewBadges.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`
- `class LibraryNewBadgePolicy`
- `class NewBadgeCohorts`

**src\QuickClip\Library\LibraryPhysicalFolderTags.Recovery.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryPhysicalFolderTags.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryQueries.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryRecordedCollections.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryReferenceCollections.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryRemux.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`
- `enum RemuxStatus`

**src\QuickClip\Library\LibraryRemuxCommit.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryRemuxProofBindings.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryRemuxRestore.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryReplayOriginalCleanup.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryReplayStorage.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryReplayUnionSummaries.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryReplayUnions.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryScopedTags.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryTagColors.cs**
- `namespace QuickClip.Library`
- `class TagPalette`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryTagManagement.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\LibraryTrash.cs**
- `namespace QuickClip.Library`
- `class LibraryIndex`

**src\QuickClip\Library\ManagedLibraryArea.cs**
- `namespace QuickClip.Library`

**src\QuickClip\Library\NativeReplayOverlapWorkflow.cs**
- `namespace QuickClip.Library`
- `class NativeReplayOverlapWorkflow`

**src\QuickClip\Library\NativeShellStorage.cs**
- `namespace QuickClip.Library`
- `class NativeVolumeStorage`
- `struct FileStandardInfo`
- `class NativeShellStorage`
- `class ShellStorageCache`
- `class Flight`

**src\QuickClip\Library\NativeStorageAccounting.cs**
- `namespace QuickClip.Library`
- `class NativeStorageAccounting`

**src\QuickClip\Library\NativeTrashJournal.SharedPreview.cs**
- `namespace QuickClip.Library`
- `class NativeTrashJournal`
- `class PreviewReads`

**src\QuickClip\Library\NativeTrashJournal.cs**
- `namespace QuickClip.Library`
- `class NativeTrashJournal`

**src\QuickClip\Library\PersonalLibrary.cs**
- `namespace QuickClip.Library`
- `class PersonalLibrary`

**src\QuickClip\Library\RangeExportDetails.cs**
- `namespace QuickClip.Library`
- `class RangeExportDetails`

**src\QuickClip\Library\RecordingCollections.ObservedVariant.cs**
- `namespace QuickClip.Library`
- `class RecordingCollectionLookup`
- `class RecordingCollections`

**src\QuickClip\Library\RecordingCollections.cs**
- `namespace QuickClip.Library`
- `class RecordingCollections`

**src\QuickClip\Library\RecordingDestinationMedia.cs**
- `namespace QuickClip.Library`
- `class RecordingDestinationMedia`

**src\QuickClip\Library\ReplayDiskAdmission.cs**
- `namespace QuickClip.Library`
- `class ReplayDiskAdmission`
- `class ActiveSave`
- `class Volume`

**src\QuickClip\Library\ReplayStorageJournal.cs**
- `namespace QuickClip.Library`
- `class ReplayStorageJournal`
- `class ScanFenceState`

**src\QuickClip\Library\SaveDeadline.cs**
- `namespace QuickClip.Library`
- `class SaveDeadline`

**src\QuickClip\Library\SavedRecordingFolders.cs**
- `namespace QuickClip.Library`
- `class SavedRecordingFolders`

**src\QuickClip\Library\TrashRetentionPolicy.cs**
- `namespace QuickClip.Library`
- `class TrashRetentionPolicy`

**src\QuickClip\MainWindow.Activity.cs**
- `namespace QuickClip`
- `class MainWindow`

**src\QuickClip\MainWindow.Chrome.cs**
- `namespace QuickClip`
- `class MainWindow`
- `struct NativeRect`
- `struct MonitorInfo`
- `struct NativePoint`

**src\QuickClip\MainWindow.GalleryOpen.cs**
- `namespace QuickClip`
- `class MainWindow`
- `class GalleryOpenVisual`

**src\QuickClip\MainWindow.MediaJobs.cs**
- `namespace QuickClip`
- `class MainWindow`

**src\QuickClip\MainWindow.Render.cs**
- `namespace QuickClip`
- `class MainWindow`
- `class StalledAnnotationWrite`

**src\QuickClip\MainWindow.xaml.cs**
- `namespace QuickClip`
- `class MainWindow`

**src\QuickClip\Media\AddedSound.cs**
- `namespace QuickClip.Media`
- `class AddedSound`

**src\QuickClip\Media\EditorExportService.Execution.cs**
- `namespace QuickClip.Media`
- `class EditorExportService`

**src\QuickClip\Media\EditorExportService.cs**
- `namespace QuickClip.Media`
- `class EditorExportService`

**src\QuickClip\Media\EditorParts.cs**
- `namespace QuickClip.Media`

**src\QuickClip\Media\EditorReplacement.cs**
- `namespace QuickClip.Media`
- `class EditorReplacement`

**src\QuickClip\Media\EditorSound.cs**
- `namespace QuickClip.Media`

**src\QuickClip\Media\Export.cs**
- `namespace QuickClip.Media`
- `enum VideoMode`
- `class ExportException`
- `class ExportBuilder`
- `class ExportRunner`

**src\QuickClip\Media\ExportProcessScope.cs**
- `namespace QuickClip.Media`
- `class ExportProcessScope`
- `struct BasicLimits`
- `struct IoCounters`
- `struct ExtendedLimits`

**src\QuickClip\Media\ExternalSoundWaveform.cs**
- `namespace QuickClip.Media`
- `class ExternalSoundWaveform`

**src\QuickClip\Media\Formats.cs**
- `namespace QuickClip.Media`
- `class Containers`
- `class VideoEncoders`

**src\QuickClip\Media\FrameScreenshots.cs**
- `namespace QuickClip.Media`
- `class FrameScreenshots`

**src\QuickClip\Media\LanShareSession.cs**
- `namespace QuickClip.Media`
- `class LanShareSession`

**src\QuickClip\Media\MediaInfo.cs**
- `namespace QuickClip.Media`
- `class VideoStreamInfo`
- `class AudioStreamInfo`
- `class MediaInfo`

**src\QuickClip\Media\MediaJobReveal.cs**
- `namespace QuickClip.Media`
- `class MediaJobReveal`

**src\QuickClip\Media\MediaJobs.cs**
- `namespace QuickClip.Media`
- `enum MediaJobState`
- `class MediaJobContext`
- `class MediaJobs`
- `class Entry`

**src\QuickClip\Media\MediaOwnership.cs**
- `namespace QuickClip.Media`
- `class VerifiedReads`
- `class MediaOwnership`
- `class Release`

**src\QuickClip\Media\MediaProbeCache.cs**
- `namespace QuickClip.Media`
- `class MediaProbeCache`

**src\QuickClip\Media\MediaProcessing.cs**
- `namespace QuickClip.Media`
- `class MediaProcessing`
- `class MediaStaging`

**src\QuickClip\Media\MediaRange.cs**
- `namespace QuickClip.Media`
- `class MediaRanges`

**src\QuickClip\Media\MediaRemux.cs**
- `namespace QuickClip.Media`
- `class MediaRemux`
- `class StagedRemux`

**src\QuickClip\Media\MediaRemuxAacEdits.cs**
- `namespace QuickClip.Media`
- `class MediaRemuxAacEdits`

**src\QuickClip\Media\MediaRemuxProof.cs**
- `namespace QuickClip.Media`
- `class MediaRemuxProof`

**src\QuickClip\Media\MediaRemuxVerification.cs**
- `namespace QuickClip.Media`
- `class MediaRemuxVerification`
- `class SourceSnapshot`
- `class Track`
- `class PacketStreams`

**src\QuickClip\Media\Montage.cs**
- `namespace QuickClip.Media`
- `class Montage`
- `class MontageTimeline`

**src\QuickClip\Media\MontagePublication.cs**
- `namespace QuickClip.Media`
- `class MontagePublication`

**src\QuickClip\Media\MotionBlur.cs**
- `namespace QuickClip.Media`
- `class MotionBlur`

**src\QuickClip\Media\MultiRangeExportGraph.cs**
- `namespace QuickClip.Media`
- `class MultiRangeExportGraph`

**src\QuickClip\Media\ShareCopy.cs**
- `namespace QuickClip.Media`
- `class ShareCopy`

**src\QuickClip\Media\ShareDestination.cs**
- `namespace QuickClip.Media`
- `enum ShareDestination`
- `enum ShareFraming`
- `class ShareDestinations`

**src\QuickClip\Media\TargetSizeExport.cs**
- `namespace QuickClip.Media`
- `class TargetSizeExport`
- `class ProgressCallback`

**src\QuickClip\Media\VerifiedWaveformCache.cs**
- `namespace QuickClip.Media`
- `class VerifiedWaveformCache`

**src\QuickClip\Media\Waveform.cs**
- `namespace QuickClip.Media`
- `class WaveformData`
- `class Waveform`

**src\QuickClip\Mpv\MpvMontagePreview.cs**
- `namespace QuickClip.Mpv`
- `class MpvMontagePreview`

**src\QuickClip\Mpv\MpvNative.cs**
- `namespace QuickClip.Mpv`
- `enum MpvFormat`
- `enum MpvEventId`
- `struct MpvEvent`
- `struct MpvEventProperty`
- `struct MpvEventEndFile`
- `struct MpvNode`
- `struct MpvNodeList`
- `struct MpvRenderParam`
- `class MpvNative`

**src\QuickClip\Mpv\MpvPlayer.cs**
- `namespace QuickClip.Mpv`
- `class MpvPlayer`

**src\QuickClip\Mpv\MpvRetainedControls.cs**
- `namespace QuickClip.Mpv`
- `class MpvRetainedControls`

**src\QuickClip\Mpv\MpvSoftwarePreview.cs**
- `namespace QuickClip.Mpv`
- `class MpvSoftwarePreview`

**src\QuickClip\Mpv\PreviewAudio.cs**
- `namespace QuickClip.Mpv`
- `class PreviewAudio`

**src\QuickClip\Mpv\VideoPreviewZoom.cs**
- `namespace QuickClip.Mpv`
- `class VideoPreviewZoom`

**src\QuickClip\Mpv\VideoPreviewZoomController.cs**
- `namespace QuickClip.Mpv`
- `class VideoPreviewZoomController`

**src\QuickClip\NativeUi\BetaLibraryPresentation.cs**
- `namespace QuickClip.NativeUi`
- `class BetaLibraryPresentation`
- `class NativeWindow`

**src\QuickClip\NativeUi\EditorLayout.cs**
- `namespace QuickClip.NativeUi`
- `class EditorLayoutMath`
- `class MixerStrip`
- `class TimelineOverview`
- `class SplitGrip`
- `class GripPeer`

**src\QuickClip\NativeUi\GalleryHoverLifetime.cs**
- `namespace QuickClip.NativeUi`
- `class GalleryHoverLifetime`
- `class Entry`

**src\QuickClip\NativeUi\LayoutMotion.cs**
- `namespace QuickClip.NativeUi`
- `class LayoutMotion`
- `class Track`

**src\QuickClip\NativeUi\ModeSelector.cs**
- `namespace QuickClip.NativeUi`
- `class ModeSelector`

**src\QuickClip\NativeUi\NativeActivityPanel.cs**
- `namespace QuickClip.NativeUi`
- `class NativeActivityPanel`

**src\QuickClip\NativeUi\NativeBannerSample.cs**
- `namespace QuickClip.NativeUi`
- `class NativeBannerSample`

**src\QuickClip\NativeUi\NativeCaptureStatus.cs**
- `namespace QuickClip.NativeUi`
- `class NativeCaptureStatus`
- `class StatusPeer`

**src\QuickClip\NativeUi\NativeCropEditor.cs**
- `namespace QuickClip.NativeUi`
- `enum CropPart`
- `class NativeCropMath`
- `class NativeCropEditor`
- `class CropPeer`

**src\QuickClip\NativeUi\NativeCustomThemeCard.Authoring.cs**
- `namespace QuickClip.NativeUi`
- `class NativeCustomThemeCard`

**src\QuickClip\NativeUi\NativeCustomThemeCard.Files.cs**
- `namespace QuickClip.NativeUi`
- `class NativeCustomThemeCard`

**src\QuickClip\NativeUi\NativeCustomThemeCard.cs**
- `namespace QuickClip.NativeUi`
- `class NativeCustomThemeCard`

**src\QuickClip\NativeUi\NativeDiscordSettings.cs**
- `namespace QuickClip.NativeUi`
- `class NativeDiscordSettings`

**src\QuickClip\NativeUi\NativeEditView.cs**
- `namespace QuickClip.NativeUi`
- `enum EditorTier`
- `class NativeEditView`

**src\QuickClip\NativeUi\NativeExternalSoundLane.cs**
- `namespace QuickClip.NativeUi`
- `class NativeExternalSoundLane`

**src\QuickClip\NativeUi\NativeFileDropLease.cs**
- `namespace QuickClip.NativeUi`
- `class NativeFileDropLease`

**src\QuickClip\NativeUi\NativeGainMath.cs**
- `namespace QuickClip.NativeUi`
- `class NativeGainMath`

**src\QuickClip\NativeUi\NativeGalleryWatcher.cs**
- `namespace QuickClip.NativeUi`
- `class GalleryDiskChanges`
- `class NativeGalleryWatcher`

**src\QuickClip\NativeUi\NativeGameActions.cs**
- `namespace QuickClip.NativeUi`
- `class NativeGameActions`

**src\QuickClip\NativeUi\NativeGameArtwork.cs**
- `namespace QuickClip.NativeUi`
- `class NativeGameArtwork`
- `interface IShellLinkW`

**src\QuickClip\NativeUi\NativeGamePresentation.cs**
- `namespace QuickClip.NativeUi`
- `enum NativeGameCommandKind`

**src\QuickClip\NativeUi\NativeGameProfileDialog.cs**
- `namespace QuickClip.NativeUi`
- `class NativeGameProfileDialog`

**src\QuickClip\NativeUi\NativeGamesView.cs**
- `namespace QuickClip.NativeUi`
- `class NativeGamesView`
- `class Row`
- `class GameTablePanel`
- `class CataloguePanel`
- `class GameList`
- `class SwitchButton`
- `class SwitchPeer`

**src\QuickClip\NativeUi\NativeJobStorageBanners.cs**
- `namespace QuickClip.NativeUi`
- `class StorageNoticeTracker`
- `class JobStorageBannerDelivery`
- `class JobStorageBannerCard`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeLibrarySession.Copy.cs**
- `namespace QuickClip.NativeUi`
- `class NativeLibrarySession`

**src\QuickClip\NativeUi\NativeLibrarySession.DragOut.cs**
- `namespace QuickClip.NativeUi`
- `class NativeLibrarySession`

**src\QuickClip\NativeUi\NativeLibrarySession.Overlap.cs**
- `namespace QuickClip.NativeUi`
- `class NativeLibrarySession`

**src\QuickClip\NativeUi\NativeLibrarySession.PhysicalFolderTags.cs**
- `namespace QuickClip.NativeUi`
- `class NativeLibrarySession`

**src\QuickClip\NativeUi\NativeLibrarySession.Remux.cs**
- `namespace QuickClip.NativeUi`
- `class NativeLibrarySession`

**src\QuickClip\NativeUi\NativeLibrarySession.ShellStorage.cs**
- `namespace QuickClip.NativeUi`
- `class NativeLibrarySession`
- `class NativeShellStorageFeed`

**src\QuickClip\NativeUi\NativeLibrarySession.TagOrganization.cs**
- `namespace QuickClip.NativeUi`
- `class NativeLibrarySession`

**src\QuickClip\NativeUi\NativeLibrarySession.cs**
- `namespace QuickClip.NativeUi`
- `class NativeLibrarySession`

**src\QuickClip\NativeUi\NativeLiveReorder.cs**
- `namespace QuickClip.NativeUi`
- `class NativeLiveReorder`
- `enum EndReason`
- `class Grip`
- `class ReorderPreview`
- `class ShiftState`

**src\QuickClip\NativeUi\NativeMediaActionStrip.cs**
- `namespace QuickClip.NativeUi`
- `class NativeMediaActionStrip`

**src\QuickClip\NativeUi\NativeMediaHeaderLayout.cs**
- `namespace QuickClip.NativeUi`
- `class NativeMediaHeaderLayout`

**src\QuickClip\NativeUi\NativeMontagePreview.cs**
- `namespace QuickClip.NativeUi`
- `class NativeMontagePreview`

**src\QuickClip\NativeUi\NativeOverlapModel.cs**
- `namespace QuickClip.NativeUi`
- `class NativeOverlapModel`

**src\QuickClip\NativeUi\NativePointerSlider.cs**
- `namespace QuickClip.NativeUi`
- `class NativePointerSlider`

**src\QuickClip\NativeUi\NativePopupPlacement.cs**
- `namespace QuickClip.NativeUi`
- `class NativePopupPlacement`

**src\QuickClip\NativeUi\NativePreviewGate.cs**
- `namespace QuickClip.NativeUi`
- `class NativePreviewGate`

**src\QuickClip\NativeUi\NativeProjectClipChooser.cs**
- `namespace QuickClip.NativeUi`
- `class NativeProjectClipChooser`

**src\QuickClip\NativeUi\NativeRecordingPreviewPopover.Presentation.cs**
- `namespace QuickClip.NativeUi`
- `enum ReplayPopoverAction`
- `class NativeWindow`
- `class ReplayPopoverBody`

**src\QuickClip\NativeUi\NativeRecordingPreviewPopover.cs**
- `namespace QuickClip.NativeUi`
- `class NativeRecordingPreviewPanel`
- `class NativeRecordingPreviewPopover`

**src\QuickClip\NativeUi\NativeReplayDuration.cs**
- `namespace QuickClip.NativeUi`
- `class NativeReplayDuration`

**src\QuickClip\NativeUi\NativeRetainedPlayer.cs**
- `namespace QuickClip.NativeUi`
- `class NativeRetainedPlayer`

**src\QuickClip\NativeUi\NativeSettingCommit.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingCommit`

**src\QuickClip\NativeUi\NativeSettingsInfoButton.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsInfoButton`

**src\QuickClip\NativeUi\NativeSettingsView.Audio.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.CaptureMethods.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.DiagnosticEvents.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.DiagnosticHistory.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.Discord.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.Displays.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.ExcludedFolders.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.ExternalPlayer.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.Feedback.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`
- `class NotificationsPage`
- `enum AssetState`
- `class DevicePicker`
- `class AnchorWordsConverter`

**src\QuickClip\NativeUi\NativeSettingsView.FeedbackSamples.cs**
- `namespace QuickClip.NativeUi`
- `class NativeFeedbackSample`
- `enum FeedbackLayer`
- `class NativeFeedbackStage`
- `class AspectHost`
- `class NativeFeedbackSplitPanel`
- `class NativeFeedbackPairPanel`

**src\QuickClip\NativeUi\NativeSettingsView.FeedbackServices.cs**
- `namespace QuickClip.NativeUi`
- `interface IFeedbackPreview`
- `enum FeedbackDeviceKind`
- `interface IDeviceCatalog`
- `interface IFeedbackHost`
- `class LiveFeedbackHost`
- `class FeedbackAssets`

**src\QuickClip\NativeUi\NativeSettingsView.LibraryPreferences.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.MicrophoneCheck.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.Presentation.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`
- `class NativeSettingsColumnsPanel`
- `class NativeSettingsSplitPanel`
- `class NativeSettingsTickPanel`
- `class NativeSettingsScene`
- `class NativeSettingsSample`
- `class NativeRecordingAreaSample`
- `class NativeDisplayPermissionSample`
- `class NativeCaptureMethodSample`
- `class NativePointerSample`
- `class NativeCameraSample`
- `class NativeCameraSplitPanel`

**src\QuickClip\NativeUi\NativeSettingsView.RecommendedQuality.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.RecordingBindings.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`
- `class NativeCameraNotice`
- `class NativeRecordingCameraPreview`

**src\QuickClip\NativeUi\NativeSettingsView.RecordingManualDesktop.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.Remaining.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`
- `class StorageUsageCards`

**src\QuickClip\NativeUi\NativeSettingsView.ServiceBindings.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.Setup.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`
- `class SetupGuide`
- `class SetupGuideCard`

**src\QuickClip\NativeUi\NativeSettingsView.Sizing.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.Status.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.Themes.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.Updates.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.Utilities.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSettingsView.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSettingsView`

**src\QuickClip\NativeUi\NativeSetupRipple.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSetupRipple`
- `class Target`
- `class Ring`

**src\QuickClip\NativeUi\NativeShellActivity.cs**
- `namespace QuickClip.NativeUi`
- `enum ShellActivityKind`
- `enum ShellActivityTarget`
- `class NativeShellActivity`

**src\QuickClip\NativeUi\NativeShellSection.cs**
- `namespace QuickClip.NativeUi`
- `class NativeShellSection`
- `class NativeShellEntrance`

**src\QuickClip\NativeUi\NativeSoundWaveform.cs**
- `namespace QuickClip.NativeUi`
- `class NativeSoundWaveform`
- `enum State`

**src\QuickClip\NativeUi\NativeThemeAuthoring.cs**
- `namespace QuickClip.NativeUi`
- `class NativeThemeColorMath`
- `class NativeThemeColorEditor`
- `class HueSurface`
- `class SaturationSurface`
- `class NativeThemeGradientMath`
- `class NativeThemeGradientSurface`
- `enum Gesture`

**src\QuickClip\NativeUi\NativeThemeCardLayout.cs**
- `namespace QuickClip.NativeUi`
- `class NativeThemeCardLayout`
- `class NativeThemeCardColumns`
- `class NativeThemeWidthCap`

**src\QuickClip\NativeUi\NativeThemeDraft.cs**
- `namespace QuickClip.NativeUi`
- `class NativeThemeDraft`

**src\QuickClip\NativeUi\NativeThemeInspector.cs**
- `namespace QuickClip.NativeUi`
- `class NativeThemeInspector`
- `class RoleGroupDescription`
- `class NativeThemeRoleLabel`

**src\QuickClip\NativeUi\NativeThemePreferences.cs**
- `namespace QuickClip.NativeUi`
- `class NativeThemePreferences`

**src\QuickClip\NativeUi\NativeThemeSample.cs**
- `namespace QuickClip.NativeUi`
- `class NativeThemeSample`
- `class RoleTarget`
- `class RolePeer`

**src\QuickClip\NativeUi\NativeTimeline.cs**
- `namespace QuickClip.NativeUi`
- `class NativeRangeMath`
- `class EditorPalette`
- `class TimelineModel`
- `class NativeTimeline`
- `enum Gesture`
- `class TimelinePeer`
- `class NativeWaveformLane`

**src\QuickClip\NativeUi\NativeTrashWorkspace.cs**
- `namespace QuickClip.NativeUi`
- `class NativeTrashWorkspace`

**src\QuickClip\NativeUi\NativeWindow.Activity.cs**
- `namespace QuickClip.NativeUi`
- `enum ShellEventSource`
- `enum ShellEventOutcome`
- `enum ShellEventFilter`
- `class ShellActivityHistory`
- `class NativeWindow`
- `class TitleJobsPresentation`

**src\QuickClip\NativeUi\NativeWindow.AddedSound.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.Chrome.cs**
- `namespace QuickClip.NativeUi`
- `class NativeTitleLayout`
- `class NativeTitleActionsLayout`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.ClipDetails.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.Collections.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.Copy.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.Destination.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.DragOut.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.ExternalPlayer.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.FolderOverview.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.GalleryDesign.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.GalleryHover.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`
- `class HoverRequest`

**src\QuickClip\NativeUi\NativeWindow.GalleryWatch.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.GalleryZoom.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.GameClipRouting.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.GameOrganization.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.GameSaveLocation.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.GameStatistics.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.LibraryDialogLayout.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`
- `class LibraryDialogLayout`

**src\QuickClip\NativeUi\NativeWindow.LibraryRecovery.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.LiveResources.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.Media.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`
- `class NativeGeometry`

**src\QuickClip\NativeUi\NativeWindow.NewBadges.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.Operations.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`
- `class SemanticStack`
- `class SemanticPeer`
- `class ProgressSweep`

**src\QuickClip\NativeUi\NativeWindow.OverlapContext.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.OverlapReview.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`
- `enum OverlapFill`
- `class OverlapReviewDialog`
- `class ReviewViewport`
- `class GroupView`
- `class OverlapDuration`
- `class OverlapReviewArtwork`

**src\QuickClip\NativeUi\NativeWindow.Overlay.cs**
- `namespace QuickClip.NativeUi`
- `class NativeOverlaySession`
- `class NativeDialogBorder`
- `class DialogPeer`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.Phone.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.PhysicalFolderTags.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.PlaybackMotion.cs**
- `namespace QuickClip.NativeUi`
- `class ScrubTrace`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.Projects.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.Qualification.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.Recorder.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`
- `enum ReplaySource`
- `enum ReplayMark`

**src\QuickClip\NativeUi\NativeWindow.ReferenceCollections.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.Remux.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.Screenshots.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.StorageFooter.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.TagOrganization.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.Toast.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.VideoCrop.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.Workspaces.cs**
- `namespace QuickClip.NativeUi`
- `class NativeWindow`

**src\QuickClip\NativeUi\NativeWindow.xaml.cs**
- `namespace QuickClip.NativeUi`
- `class NativeGalleryRow`
- `class GalleryRowPresenter`
- `class NativeGalleryHeaderLayout`
- `class NativeWindow`
- `class SidebarMarquee`

**src\QuickClip\NativeUi\NativeWorkspaceContracts.cs**
- `namespace QuickClip.NativeUi`

**src\QuickClip\NativeUi\ResizeContinuityOracle.cs**
- `namespace QuickClip.NativeUi`
- `class ResizeContinuityOracle`

**src\QuickClip\NativeUi\TimelineViewport.cs**
- `namespace QuickClip.NativeUi`
- `class TimelineViewport`

**src\QuickClip\NativeUi\VIcon.cs**
- `namespace QuickClip.NativeUi`
- `class VIcon`

**src\QuickClip\NativeUi\WatchView.xaml.cs**
- `namespace QuickClip.NativeUi`
- `class AspectFitPanel`
- `class WatchView`

**src\QuickClip\NativeUi\WaveformBins.cs**
- `namespace QuickClip.NativeUi`
- `class WaveformBins`

**src\QuickClip\Recording\AudioRouting.cs**
- `namespace QuickClip.Recording`
- `class AudioRouting`

**src\QuickClip\Recording\AudioRoutingPreferences.cs**
- `namespace QuickClip.Recording`

**src\QuickClip\Recording\AudioSourcePlan.cs**
- `namespace QuickClip.Recording`

**src\QuickClip\Recording\AutomaticRemuxAttempt.cs**
- `namespace QuickClip.Recording`
- `class AutomaticRemuxAttempt`
- `class AutomaticRemuxQueue`

**src\QuickClip\Recording\CameraOptions.cs**
- `namespace QuickClip.Recording`
- `enum CameraStatus`

**src\QuickClip\Recording\CameraPlacement.cs**
- `namespace QuickClip.Recording`
- `enum CameraEdge`
- `class CameraPlacement`

**src\QuickClip\Recording\CaptureEngine.AudioSignal.cs**
- `namespace QuickClip.Recording`
- `class CaptureEngine`
- `struct NativeAudioSignal`

**src\QuickClip\Recording\CaptureEngine.Camera.cs**
- `namespace QuickClip.Recording`
- `class CaptureEngine`
- `enum CameraConfiguration`

**src\QuickClip\Recording\CaptureEngine.IsolatedAudioPlan.cs**
- `namespace QuickClip.Recording`
- `class CaptureEngine`
- `struct IsolatedAudioSourceV1`
- `struct IsolatedAudioPlanV1`

**src\QuickClip\Recording\CaptureEngine.VoiceTap.cs**
- `namespace QuickClip.Recording`
- `class CaptureEngine`

**src\QuickClip\Recording\CaptureEngine.cs**
- `namespace QuickClip.Recording`
- `class CaptureEngine`
- `enum MonitorBackend`
- `enum VideoLoss`
- `enum NvencSpeed`
- `struct VideoOptions`
- `class ObsNtCapability`
- `class LeaseHandle`
- `struct Config`
- `struct Stats`
- `struct ReplayMemoryStats`
- `struct Output`
- `struct AudioDevice`
- `struct EndpointConfig`
- `class DiagnosticCallback`
- `struct ProcessLoopbackProbe`
- `struct ReplayPosition`
- `struct ReplaySpan`
- `struct ReplayAnchor`
- `struct ReplayVideo`
- `enum ProofOwnershipStatus`
- `struct ProofOwnership`
- `enum ObsContentState`
- `struct ObsContentHealth`
- `struct WindowMotionResult`

**src\QuickClip\Recording\CaptureRecoveryPolicy.cs**
- `namespace QuickClip.Recording`
- `class CaptureRecoveryPolicy`
- `enum Verdict`

**src\QuickClip\Recording\CaptureSourcePolicy.cs**
- `namespace QuickClip.Recording`
- `enum AutomaticObsFallback`
- `enum AutomaticGameCaptureSource`
- `class CaptureSourcePolicy`

**src\QuickClip\Recording\Companion\ActivityClassifier.cs**
- `namespace QuickClip.Recording.Companion`
- `enum ActivityState`
- `class ActivityClassifier`

**src\QuickClip\Recording\Companion\ActivityProbe.cs**
- `namespace QuickClip.Recording.Companion`
- `class ActivityProbe`
- `struct WindowBounds`

**src\QuickClip\Recording\Companion\CoreAudioInterfaces.cs**
- `namespace QuickClip.Recording.Companion`
- `class MMDeviceEnumerator`
- `interface IMMDeviceEnumerator`
- `interface IMMDeviceCollection`
- `interface IMMDevice`
- `interface IAudioSessionManager`
- `interface IAudioSessionManager2`
- `interface IAudioSessionEnumerator`
- `interface IAudioSessionControl`
- `interface IAudioSessionControl2`
- `interface ISimpleAudioVolume`
- `interface IAudioSessionEvents`

**src\QuickClip\Recording\Companion\DiscordCompositionOptions.cs**
- `namespace QuickClip.Recording.Companion`

**src\QuickClip\Recording\Companion\DiscordDisplayAuthorization.cs**
- `namespace QuickClip.Recording.Companion`
- `class DiscordDisplayAuthorization`

**src\QuickClip\Recording\Companion\DiscordGroupPolicy.cs**
- `namespace QuickClip.Recording.Companion`
- `enum DiscordCaptureMode`
- `enum DiscordGroupStatus`
- `class DiscordGroupPolicy`
- `class DiscordEvidence`

**src\QuickClip\Recording\DiscordConfiguration.cs**
- `namespace QuickClip.Recording`

**src\QuickClip\Recording\EndpointAudio.cs**
- `namespace QuickClip.Recording`
- `enum EndpointFlow`
- `enum EndpointStage`
- `class EndpointAudio`

**src\QuickClip\Recording\ForegroundGameHandoff.cs**
- `namespace QuickClip.Recording`
- `class ForegroundGameHandoff`

**src\QuickClip\Recording\GameCaptureRouting.cs**
- `namespace QuickClip.Recording`
- `class GameCaptureRouting`
- `class GameCaptureSessions`

**src\QuickClip\Recording\GameDetector.Passive.cs**
- `namespace QuickClip.Recording`
- `class GameDetector`

**src\QuickClip\Recording\GameDetector.cs**
- `namespace QuickClip.Recording`
- `class GameDetector`

**src\QuickClip\Recording\ManualDesktopStatus.cs**
- `namespace QuickClip.Recording`
- `enum ManualDesktopAvailability`
- `enum ManualDesktopPhase`

**src\QuickClip\Recording\MicrophoneSampleWave.cs**
- `namespace QuickClip.Recording`
- `class MicrophoneSampleWave`

**src\QuickClip\Recording\MicrophoneSignal.cs**
- `namespace QuickClip.Recording`
- `class MicrophoneSignal`

**src\QuickClip\Recording\Microphones.cs**
- `namespace QuickClip.Recording`
- `class Microphones`

**src\QuickClip\Recording\Monitors.cs**
- `namespace QuickClip.Recording`
- `class Monitors`
- `struct MonitorDevice`
- `struct DISPLAYCONFIG_PATH_SOURCE_INFO`
- `struct DISPLAYCONFIG_PATH_TARGET_INFO`
- `struct DISPLAYCONFIG_PATH_INFO`
- `struct DISPLAYCONFIG_MODE_INFO`
- `struct DISPLAYCONFIG_DEVICE_INFO_HEADER`
- `struct DISPLAYCONFIG_SOURCE_DEVICE_NAME`
- `struct DISPLAYCONFIG_TARGET_DEVICE_NAME`

**src\QuickClip\Recording\Obs\ObsAutomaticAdmission.cs**
- `namespace QuickClip.Recording.Obs`
- `class ObsAutomaticAdmission`

**src\QuickClip\Recording\Obs\ObsGameTarget.cs**
- `namespace QuickClip.Recording.Obs`
- `enum TargetVerdict`
- `interface IWindowTargetProbe`
- `interface IWindowWatch`
- `interface IWindowLifetimeWatcher`
- `class ObsTargetAdmission`
- `class ObsTargetControl`
- `class CaptureAdmission`
- `interface IObsTargetCapture`
- `interface IHostLineSource`
- `class ObsTargetLoop`
- `class ConsoleLineSource`
- `class WinEventLifetimeWatcher`
- `class Win32WindowWatch`
- `struct Msg`
- `class Win32TargetProbe`

**src\QuickClip\Recording\Obs\ObsHookEpoch.cs**
- `namespace QuickClip.Recording.Obs`
- `enum ObsHookProof`
- `class ObsHookEpoch`

**src\QuickClip\Recording\Obs\ObsHostProcess.cs**
- `namespace QuickClip.Recording.Obs`
- `enum ObsHostOutcome`
- `class ObsHostProcess`

**src\QuickClip\Recording\Obs\ObsNtBrokerLease.cs**
- `namespace QuickClip.Recording.Obs`
- `class ObsNtBrokerLease`

**src\QuickClip\Recording\Obs\ObsNtPinnedPayload.cs**
- `namespace QuickClip.Recording.Obs`
- `class ObsNtPinnedPayload`

**src\QuickClip\Recording\Obs\ObsStockModuleGate.cs**
- `namespace QuickClip.Recording.Obs`
- `class ObsStockModuleGate`

**src\QuickClip\Recording\Obs\ObsTargetOwner.cs**
- `namespace QuickClip.Recording.Obs`
- `enum OwnerTargetState`
- `class ObsTargetOwner`

**src\QuickClip\Recording\Obs\ObsTrialSession.cs**
- `namespace QuickClip.Recording.Obs`
- `class ObsGameUnavailableException`
- `class ObsTrialSession`
- `class LocalRefusingProxy`

**src\QuickClip\Recording\PreferredCaptureAttempt.cs**
- `namespace QuickClip.Recording`
- `enum CaptureAttemptScope`
- `enum CaptureStartKind`
- `enum CaptureAttemptStep`
- `enum CaptureAttemptStatus`
- `enum CaptureAttemptState`
- `enum CaptureDeliveryVerdict`
- `enum CaptureFallbackNotice`
- `class PreferredCaptureAttempt`

**src\QuickClip\Recording\ProcessScan.cs**
- `namespace QuickClip.Recording`
- `class ProcessScan`
- `struct PROCESSENTRY32W`
- `class AppFinder`
- `class ChatApps`
- `class MusicApps`

**src\QuickClip\Recording\Recorder.AudioRouting.cs**
- `namespace QuickClip.Recording`
- `enum AudioRoutingApplyResult`
- `class Recorder`

**src\QuickClip\Recording\Recorder.Camera.cs**
- `namespace QuickClip.Recording`
- `class Recorder`

**src\QuickClip\Recording\Recorder.CameraSettings.cs**
- `namespace QuickClip.Recording`
- `class Recorder`

**src\QuickClip\Recording\Recorder.DesktopSettings.cs**
- `namespace QuickClip.Recording`
- `class Recorder`

**src\QuickClip\Recording\Recorder.Discord.cs**
- `namespace QuickClip.Recording`
- `class Recorder`

**src\QuickClip\Recording\Recorder.DiscordSettings.cs**
- `namespace QuickClip.Recording`
- `class Recorder`

**src\QuickClip\Recording\Recorder.DisplaySettings.cs**
- `namespace QuickClip.Recording`
- `class Recorder`

**src\QuickClip\Recording\Recorder.EncoderSettings.cs**
- `namespace QuickClip.Recording`
- `class Recorder`

**src\QuickClip\Recording\Recorder.OwnedFixture.cs**
- `namespace QuickClip.Recording`
- `class OwnedUtilityFixtureScope`
- `class OwnedFixtureFence`
- `class Recorder`

**src\QuickClip\Recording\Recorder.Preview.cs**
- `namespace QuickClip.Recording`
- `class Recorder`

**src\QuickClip\Recording\Recorder.RecommendedQuality.cs**
- `namespace QuickClip.Recording`
- `class Recorder`

**src\QuickClip\Recording\Recorder.ServiceSettings.cs**
- `namespace QuickClip.Recording`
- `class ReplayReadiness`
- `class Recorder`

**src\QuickClip\Recording\Recorder.SettingsMicrophoneCheck.cs**
- `namespace QuickClip.Recording`
- `class Recorder`

**src\QuickClip\Recording\Recorder.Setup.cs**
- `namespace QuickClip.Recording`
- `class Recorder`

**src\QuickClip\Recording\Recorder.Utilities.cs**
- `namespace QuickClip.Recording`
- `class Recorder`

**src\QuickClip\Recording\Recorder.cs**
- `namespace QuickClip.Recording`
- `class Recorder`

**src\QuickClip\Recording\RecordingAudioMix.cs**
- `namespace QuickClip.Recording`
- `class RecordingAudioMix`

**src\QuickClip\Recording\RecordingLifecycle.cs**
- `namespace QuickClip.Recording`
- `enum RecordingMode`
- `class MinimizedGameSuspension`
- `class RecordingLifecycle`

**src\QuickClip\Recording\RecordingPresets.cs**
- `namespace QuickClip.Recording`
- `enum RecordingQuality`
- `class RecordingPresets`

**src\QuickClip\Recording\RecordingPreview.cs**
- `namespace QuickClip.Recording`
- `enum RecordingPreviewStatus`
- `class RecordingPreviewController`
- `class CaptureEngine`

**src\QuickClip\Recording\RecordingVideoOptions.cs**
- `namespace QuickClip.Recording`

**src\QuickClip\Recording\ReplayAdmissionOrder.cs**
- `namespace QuickClip.Recording`
- `interface IReplayAdmissionQueue`
- `class ReplayAdmissionOrder`

**src\QuickClip\Recording\ReplayAutoConsolidation.cs**
- `namespace QuickClip.Recording`
- `class ReplayAutoConsolidation`
- `class Group`

**src\QuickClip\Recording\ReplayMarkers.cs**
- `namespace QuickClip.Recording`
- `enum ReplayCaptureBackend`
- `class ReplayMarkers`
- `enum ReplaySaveStage`
- `class ReplaySaveActivityTracker`
- `class ReplaySaveGate`
- `class RemuxSaveScope`

**src\QuickClip\Recording\ReplayOriginalFormat.cs**
- `namespace QuickClip.Recording`
- `class ReplayOriginalFormat`

**src\QuickClip\Recording\ReplayOverlap.cs**
- `namespace QuickClip.Recording`
- `class ReplayOverlap`

**src\QuickClip\Recording\ReplayOverlapService.cs**
- `namespace QuickClip.Recording`
- `class ReplayOverlapService`
- `class CoveredSourceNotRedundantException`

**src\QuickClip\Recording\ReplaySegmentCatalog.FolderMoves.cs**
- `namespace QuickClip.Recording`
- `class ReplaySegmentCatalog`

**src\QuickClip\Recording\ReplaySegmentCatalog.Proofs.cs**
- `namespace QuickClip.Recording`
- `class ReplaySegmentCatalog`

**src\QuickClip\Recording\ReplaySegmentCatalog.Remux.cs**
- `namespace QuickClip.Recording`
- `class ReplaySegmentCatalog`
- `class RemuxAdmission`

**src\QuickClip\Recording\ReplaySegmentCatalog.Union.cs**
- `namespace QuickClip.Recording`
- `class ReplaySegmentCatalog`

**src\QuickClip\Recording\ReplaySegmentCatalog.cs**
- `namespace QuickClip.Recording`
- `class ReplaySegmentCatalog`

**src\QuickClip\Recording\SettingsMicrophoneCheck.cs**
- `namespace QuickClip.Recording`
- `class SettingsMicrophoneCheck`

**src\QuickClip\Recording\SharedReplayExporter.cs**
- `namespace QuickClip.Recording`
- `class SharedReplayExporter`

**src\QuickClip\Recording\SharedReplayManifest.cs**
- `namespace QuickClip.Recording`
- `class SourcePoolUnavailableException`
- `class PlaybackReads`

**src\QuickClip\Recording\SharedReplayMaterializer.cs**
- `namespace QuickClip.Recording`
- `class SharedReplayMaterializer`

**src\QuickClip\Recording\SharedReplayPlayback.cs**
- `namespace QuickClip.Recording`
- `class SharedReplayPlayback`

**src\QuickClip\Recording\SharedReplaySourceProtection.cs**
- `namespace QuickClip.Recording`
- `class SharedReplaySourceProtection`
- `struct FileStandardInfo`

**src\QuickClip\Recording\SharedReplayStore.cs**
- `namespace QuickClip.Recording`
- `class SharedReplayStore`

**src\QuickClip\Recording\SharedTimelinePlanner.cs**
- `namespace QuickClip.Recording`
- `class SharedTimelinePlanner`
- `class SliceLimitException`

**src\QuickClip\Recording\StandardReplayPublication.cs**
- `namespace QuickClip.Recording`
- `class StandardReplayPublication`
- `enum Stage`
- `class Timing`

**src\QuickClip\Recording\UtilityRecordingPolicy.cs**
- `namespace QuickClip.Recording`
- `enum UtilityCondition`
- `class UtilityRetryCooldown`
- `class UtilityRecordingPolicy`
- `class ListConverter`

**src\QuickClip\Recording\VideoBenchmark.cs**
- `namespace QuickClip.Recording`
- `class VideoBenchmark`

**src\QuickClip\Recording\Voice\PhraseMatcher.cs**
- `namespace QuickClip.Recording.Voice`
- `class PhraseMatcher`

**src\QuickClip\Recording\Voice\Resampler48To16.cs**
- `namespace QuickClip.Recording.Voice`
- `class Resampler48To16`

**src\QuickClip\Recording\Voice\SpeechModels.cs**
- `namespace QuickClip.Recording.Voice`
- `class VadState`
- `class SpeechModels`

**src\QuickClip\Recording\Voice\VoiceClipSettings.cs**
- `namespace QuickClip.Recording.Voice`
- `class VoiceClipSettings`
- `class Converter`

**src\QuickClip\Recording\Voice\VoiceClipping.cs**
- `namespace QuickClip.Recording.Voice`
- `interface IVoiceMicSource`
- `class NativeVoiceMicSource`
- `class VoiceClipping`

**src\QuickClip\Recording\Voice\VoiceModelLocation.cs**
- `namespace QuickClip.Recording.Voice`
- `enum VoiceModelState`
- `class VoiceModelLocation`

**src\QuickClip\Recording\Voice\VoicePhrase.cs**
- `namespace QuickClip.Recording.Voice`
- `enum EnrollProblem`
- `enum EnrollVerdict`
- `class VoicePhrase`

**src\QuickClip\Recording\Voice\VoicePhraseProfile.cs**
- `namespace QuickClip.Recording.Voice`
- `enum VoiceProfileState`
- `class VoicePhraseProfile`

**src\QuickClip\Recording\Voice\VoiceRouting.cs**
- `namespace QuickClip.Recording.Voice`
- `class VoiceRouting`

**src\QuickClip\Recording\Voice\VoiceSegmenter.cs**
- `namespace QuickClip.Recording.Voice`
- `class VoiceSegmenter`

**src\QuickClip\Recording\Voice\VoiceThresholds.cs**
- `namespace QuickClip.Recording.Voice`
- `enum VoiceSensitivity`
- `class VoiceThresholds`

**src\QuickClip\Recording\Voice\VoiceTrigger.cs**
- `namespace QuickClip.Recording.Voice`
- `class VoiceTrigger`

**src\QuickClip\Recording\Voice\WavFile.cs**
- `namespace QuickClip.Recording.Voice`
- `class WavFile`

**src\QuickClip\Recording\Voice\Wsola.cs**
- `namespace QuickClip.Recording.Voice`
- `class Wsola`

**src\QuickClip\SharingProfiles.cs**
- `namespace QuickClip`
- `class SharingProfiles`
- `class ListConverter`
- `class IdConverter`

**src\QuickClip\Shell\AppHost.cs**
- `namespace QuickClip.Shell`
- `class AppHost`
- `struct NOTIFYICONDATAW`

**src\QuickClip\Shell\AppVolume.cs**
- `namespace QuickClip.Shell`
- `class AppVolume`
- `class Device`
- `class SessionEvents`

**src\QuickClip\Shell\BackgroundActivity.cs**
- `namespace QuickClip.Shell`
- `class BackgroundActivity`

**src\QuickClip\Shell\CaptureAlertPolicy.cs**
- `namespace QuickClip.Shell`
- `enum CaptureAlertKind`
- `class CaptureAlertPolicy`

**src\QuickClip\Shell\CaptureHealthSignal.cs**
- `namespace QuickClip.Shell`
- `enum CaptureHealthState`
- `class CaptureHealthSignal`

**src\QuickClip\Shell\ClipFeedback.cs**
- `namespace QuickClip.Shell`
- `enum OverlayAnchor`
- `enum OverlayAnimation`
- `enum OverlayStyle`
- `enum OverlayImageFit`
- `enum ClipEvent`
- `enum ClipNotificationMode`

**src\QuickClip\Shell\ClipNotificationOverlay.cs**
- `namespace QuickClip.Shell`
- `class ClipNotificationOverlay`
- `struct MonitorInfo`

**src\QuickClip\Shell\ClipOverlayImage.cs**
- `namespace QuickClip.Shell`
- `class ClipOverlayImage`

**src\QuickClip\Shell\ClipSound.cs**
- `namespace QuickClip.Shell`
- `class ClipSound`

**src\QuickClip\Shell\ClipSoundCustom.cs**
- `namespace QuickClip.Shell`
- `class ClipSoundCustom`

**src\QuickClip\Shell\ClipSoundOutput.cs**
- `namespace QuickClip.Shell`
- `class ClipSoundOutput`
- `struct PropertyKey`
- `struct PropVariant`
- `interface IClipSoundEndpoint`
- `interface IClipSoundPropertyStore`
- `interface IClipSoundAudioClient`
- `interface IClipSoundRenderClient`

**src\QuickClip\Shell\CoreAudio.cs**
- `namespace QuickClip.Shell`
- `class CoreAudio`
- `class MMDeviceEnumerator`
- `interface IMMDeviceEnumerator`
- `interface IMMDeviceCollection`
- `interface IMMDevice`
- `interface IAudioSessionManager`
- `interface IAudioSessionManager2`
- `interface IAudioSessionEnumerator`
- `interface IAudioSessionControl`
- `interface IAudioSessionControl2`
- `interface ISimpleAudioVolume`
- `interface IAudioSessionEvents`

**src\QuickClip\Shell\ExternalPlayer.cs**
- `namespace QuickClip.Shell`
- `class ExternalPlayer`

**src\QuickClip\Shell\FeedbackVisuals.cs**
- `namespace QuickClip.Shell`
- `class FeedbackPalette`
- `class FeedbackIcons`
- `enum BannerKind`
- `class NotificationBanner`
- `class FeedbackMotion`

**src\QuickClip\Shell\Hotkey.cs**
- `namespace QuickClip.Shell`

**src\QuickClip\Shell\MicrophoneIndicatorSignal.cs**
- `namespace QuickClip.Shell`
- `enum MicrophoneIndicatorState`
- `class MicrophoneIndicatorSignal`

**src\QuickClip\Shell\RecordingHotkeys.cs**
- `namespace QuickClip.Shell`
- `enum RecordingCommand`
- `enum HotkeyRegistration`
- `class RecordingHotkeys`

**src\QuickClip\Shell\RecordingHudView.cs**
- `namespace QuickClip.Shell`
- `class RecordingHudView`

**src\QuickClip\Shell\RecordingIndicator.cs**
- `namespace QuickClip.Shell`
- `class RecordingIndicator`

**src\QuickClip\Shell\RecordingStartupPreferences.cs**
- `namespace QuickClip.Shell`

**src\QuickClip\Shell\RecordingStatusIcon.cs**
- `namespace QuickClip.Shell`
- `enum RecordingBadge`
- `class RecordingStatusIcon`

**src\QuickClip\Shell\ShellClipboard.cs**
- `namespace QuickClip.Shell`
- `class ShellClipboard`
- `interface IShellItem`

**src\QuickClip\Shell\ShellIntegration.cs**
- `namespace QuickClip.Shell`
- `class ShellIntegration`
- `class RecycleBin`

**src\QuickClip\Shell\ShellRecycle.cs**
- `namespace QuickClip.Shell`
- `class ShellRecycle`
- `interface IShellItem`
- `interface IFileOperation`
- `interface IProgressSink`
- `class RecycleOnly`

**src\QuickClip\Shell\Startup.cs**
- `namespace QuickClip.Shell`
- `class Startup`
- `class SingleInstance`

**src\QuickClip\Shell\WebmOverlayAnimation.cs**
- `namespace QuickClip.Shell`
- `class WebmOverlayAnimation`

**src\QuickClip\Themes\ThemeDocument.cs**
- `namespace QuickClip.Themes`
- `enum ThemeHeaderPaint`
- `class SavedThemes`

**src\QuickClip\Themes\ThemeGradient.cs**
- `namespace QuickClip.Themes`

**src\QuickClip\Themes\ThemePalette.cs**
- `namespace QuickClip.Themes`
- `enum ThemeChoice`
- `enum ThemeColor`
- `class ThemePalette`

**src\QuickClip\Themes\ThemeReadability.cs**
- `namespace QuickClip.Themes`
- `class ThemeReadability`

**src\QuickClip\Themes\ThemeResources.cs**
- `namespace QuickClip.Themes`
- `class ThemeResources`

**src\QuickClip\Updates\AppVersion.cs**
- `namespace QuickClip.Updates`

**src\QuickClip\Updates\LegacyMigrationBridgePreflight.cs**
- `namespace QuickClip.Updates`
- `class LegacyMigrationBridgePreflight`

**src\QuickClip\Updates\LibraryContentProof.cs**
- `namespace QuickClip.Updates`
- `class LibraryContentProof`

**src\QuickClip\Updates\MuninnReleaseFeed.cs**
- `namespace QuickClip.Updates`
- `class MuninnReleaseFeed`

**src\QuickClip\Updates\PersonalInstaller.cs**
- `namespace QuickClip.Updates`
- `class PersonalInstaller`
- `class Handoff`

**src\QuickClip\Updates\PersonalProfileMigration.cs**
- `namespace QuickClip.Updates`
- `class PersonalProfileMigrationException`
- `class PersonalProfileMigration`
- `struct DirectoryRenameInfo`
- `class Work`

**src\QuickClip\Updates\ReleaseNotes.cs**
- `namespace QuickClip.Updates`
- `enum NoteBlockKind`
- `enum NoteSpanKind`
- `class ReleaseNotes`

**src\QuickClip\Updates\Updater.cs**
- `namespace QuickClip.Updates`
- `class Updater`

**src\QuickClip\Util.cs**
- `namespace QuickClip`
- `class Deps`
- `class Proc`
- `class Fmt`

**src\QuickClip\Views\AppearanceSettings.xaml.cs**
- `namespace QuickClip.Views`
- `class AppearanceSettings`

**src\QuickClip\Views\ClipDeleteDialog.xaml.cs**
- `namespace QuickClip.Views`
- `class ClipDeleteDialog`

**src\QuickClip\Views\ClipDetailsEditor.xaml.cs**
- `namespace QuickClip.Views`
- `class ClipDetailsEditor`

**src\QuickClip\Views\CustomThemeEditor.xaml.cs**
- `namespace QuickClip.Views`
- `class CustomThemeEditor`

**src\QuickClip\Views\DiagnosticsView.xaml.cs**
- `namespace QuickClip.Views`
- `class DiagnosticsView`

**src\QuickClip\Views\EditorSource.cs**
- `namespace QuickClip.Views`
- `enum EditorSourceState`
- `class EditorSource`

**src\QuickClip\Views\EditorTrimPlayback.cs**
- `namespace QuickClip.Views`
- `class EditorTrimPlayback`

**src\QuickClip\Views\EditorView.Draft.cs**
- `namespace QuickClip.Views`
- `class EditorView`

**src\QuickClip\Views\EditorView.ExternalPlayer.cs**
- `namespace QuickClip.Views`
- `class EditorView`

**src\QuickClip\Views\EditorView.Fullscreen.cs**
- `namespace QuickClip.Views`
- `class EditorView`

**src\QuickClip\Views\EditorView.MediaJobs.cs**
- `namespace QuickClip.Views`
- `class EditorView`

**src\QuickClip\Views\EditorView.Source.cs**
- `namespace QuickClip.Views`
- `class EditorView`

**src\QuickClip\Views\EditorView.xaml.cs**
- `namespace QuickClip.Views`
- `class EditorView`

**src\QuickClip\Views\ExternalPlayerDialogs.cs**
- `namespace QuickClip.Views`
- `class ExternalPlayerDialogs`

**src\QuickClip\Views\GalleryHoverPreview.cs**
- `namespace QuickClip.Views`
- `class GalleryHoverPreview`

**src\QuickClip\Views\GalleryView.Collections.cs**
- `namespace QuickClip.Views`
- `class GalleryView`

**src\QuickClip\Views\GalleryView.Edits.cs**
- `namespace QuickClip.Views`
- `class GalleryView`

**src\QuickClip\Views\GalleryView.GameHub.cs**
- `namespace QuickClip.Views`
- `class GalleryView`

**src\QuickClip\Views\GalleryView.Overlaps.cs**
- `namespace QuickClip.Views`
- `class GalleryView`

**src\QuickClip\Views\GalleryView.SmoothScroll.cs**
- `namespace QuickClip.Views`
- `class GalleryView`

**src\QuickClip\Views\GalleryView.Tags.cs**
- `namespace QuickClip.Views`
- `class GalleryView`

**src\QuickClip\Views\GalleryView.Zoom.cs**
- `namespace QuickClip.Views`
- `class GalleryView`

**src\QuickClip\Views\GalleryView.xaml.cs**
- `namespace QuickClip.Views`
- `class GalleryView`

**src\QuickClip\Views\GamesSettingsView.Collections.cs**
- `namespace QuickClip.Views`
- `class GamesSettingsView`

**src\QuickClip\Views\GamesSettingsView.Row.cs**
- `namespace QuickClip.Views`
- `class GamesSettingsView`
- `enum DetectionIssue`
- `class GameRow`

**src\QuickClip\Views\GamesSettingsView.xaml.cs**
- `namespace QuickClip.Views`
- `class GamesSettingsView`

**src\QuickClip\Views\LibraryInventory.cs**
- `namespace QuickClip.Views`
- `enum InventoryCategory`
- `enum InventoryRootState`
- `interface ILibraryInventorySource`
- `class StorageDashboardModel`

**src\QuickClip\Views\ModalDialog.cs**
- `namespace QuickClip.Views`
- `class ModalDialog`

**src\QuickClip\Views\PlayerView.xaml.cs**
- `namespace QuickClip.Views`
- `class PlayerView`

**src\QuickClip\Views\ProjectView.xaml.cs**
- `namespace QuickClip.Views`
- `class ProjectClip`
- `class ProjectView`

**src\QuickClip\Views\RecordingDimensions.cs**
- `namespace QuickClip.Views`
- `class RecordingDimensions`

**src\QuickClip\Views\ReplayOverlapWindow.xaml.cs**
- `namespace QuickClip.Views`
- `class ReplayOverlapWindow`

**src\QuickClip\Views\SettingsView.Camera.cs**
- `namespace QuickClip.Views`
- `class SettingsView`

**src\QuickClip\Views\SettingsView.ClipFeedback.cs**
- `namespace QuickClip.Views`
- `class SettingsView`

**src\QuickClip\Views\SettingsView.Discord.cs**
- `namespace QuickClip.Views`
- `class SettingsView`

**src\QuickClip\Views\SettingsView.Displays.cs**
- `namespace QuickClip.Views`
- `class SettingsView`

**src\QuickClip\Views\SettingsView.EndpointAudio.cs**
- `namespace QuickClip.Views`
- `class SettingsView`

**src\QuickClip\Views\SettingsView.Experience.cs**
- `namespace QuickClip.Views`
- `class SettingsView`

**src\QuickClip\Views\SettingsView.ExternalPlayer.cs**
- `namespace QuickClip.Views`
- `class SettingsView`

**src\QuickClip\Views\SettingsView.GameProfiles.cs**
- `namespace QuickClip.Views`
- `class SettingsView`

**src\QuickClip\Views\SettingsView.Hotkeys.cs**
- `namespace QuickClip.Views`
- `class SettingsView`

**src\QuickClip\Views\SettingsView.Interface.cs**
- `namespace QuickClip.Views`
- `class SettingsView`

**src\QuickClip\Views\SettingsView.Library.cs**
- `namespace QuickClip.Views`
- `class SettingsView`

**src\QuickClip\Views\SettingsView.MicrophoneSignal.cs**
- `namespace QuickClip.Views`
- `class SettingsView`
- `class MicrophoneMeter`

**src\QuickClip\Views\SettingsView.RecordingDimensions.cs**
- `namespace QuickClip.Views`
- `class SettingsView`

**src\QuickClip\Views\SettingsView.ReplayOverlap.cs**
- `namespace QuickClip.Views`
- `class SettingsView`

**src\QuickClip\Views\SettingsView.Startup.cs**
- `namespace QuickClip.Views`
- `class SettingsView`

**src\QuickClip\Views\SettingsView.Updates.cs**
- `namespace QuickClip.Views`
- `class SettingsView`

**src\QuickClip\Views\SettingsView.xaml.cs**
- `namespace QuickClip.Views`
- `class SettingsView`

**src\QuickClip\Views\SharingDialogs.cs**
- `namespace QuickClip.Views`
- `class SharingDialogs`

**src\QuickClip\Views\StorageDashboard.xaml.cs**
- `namespace QuickClip.Views`
- `class StorageDashboard`

**src\QuickClip\Views\TextPrompt.xaml.cs**
- `namespace QuickClip.Views`
- `class TextPrompt`

**src\QuickClip\Views\WhatsNewView.xaml.cs**
- `namespace QuickClip.Views`
- `class WhatsNewView`

**src\QuickClip\Web\AppSnapshotService.cs**
- `namespace QuickClip.Web`
- `class AppSnapshotMapping`
- `class AppSnapshotService`

**src\QuickClip\Web\BridgeDispatcher.cs**
- `namespace QuickClip.Web`
- `interface IBridgeTransport`
- `class BridgeDispatcher`

**src\QuickClip\Web\BridgeProtocol.cs**
- `namespace QuickClip.Web`
- `class BridgeProtocol`
- `class BridgeException`
- `struct BridgeParams`

**src\QuickClip\Web\LibraryPageService.cs**
- `namespace QuickClip.Web`
- `class SessionMediaRegistry`
- `class LibraryPageService`
- `class SharedPlaybackReads`

**src\QuickClip\Web\NativeDiskOrganization.cs**
- `namespace QuickClip.Web`
- `class NativeDiskOrganization`

**src\QuickClip\Web\NativeSurfaceHost.cs**
- `namespace QuickClip.Web`
- `class NativeSurfaceHost`

**src\QuickClip\Web\NativeSurfaceLayout.cs**
- `namespace QuickClip.Web`
- `enum SurfaceHideReason`
- `class NativeSurfaceLayout`
- `class NativeSurfaceState`

**src\QuickClip\Web\PlaybackAudioPlan.cs**
- `namespace QuickClip.Web`

**src\QuickClip\Web\PlaybackContract.cs**
- `namespace QuickClip.Web`
- `enum PlaybackAction`
- `class PlaybackContract`

**src\QuickClip\Web\PlaybackController.cs**
- `namespace QuickClip.Web`
- `interface IPlaybackEngine`
- `interface ISurfaceGeometry`
- `interface IPlaybackVideoGeometrySource`
- `interface IPlaybackPositionSource`
- `interface IPlaybackScrubEngine`
- `interface IPlaybackRoutingSeek`
- `class MpvPlaybackEngine`
- `class PlaybackController`

**src\QuickClip\Web\ThumbnailFlights.cs**
- `namespace QuickClip.Web`
- `class ThumbnailReadLeases`
- `class Share`
- `class ThumbnailFlights`
- `class Flight`

**src\QuickClip\Web\WebBridgeSession.cs**
- `namespace QuickClip.Web`
- `interface IWebHostWindow`
- `class WebBridgeSession`

**src\QuickClip\Web\WebEditDraftService.cs**
- `namespace QuickClip.Web`
- `class WebEditDraftService`

**src\QuickClip\Web\WebEditorService.cs**
- `namespace QuickClip.Web`
- `class WebEditorService`

**src\QuickClip\Web\WebHostLifecycle.cs**
- `namespace QuickClip.Web`
- `enum WebHostPhase`
- `class WebHostLifecycle`

**src\QuickClip\Web\WebHostWindow.cs**
- `namespace QuickClip.Web`
- `class WebPreview`
- `class WebHostWindow`
- `struct NativeRect`
- `struct MonitorInfo`

**src\QuickClip\Web\WebLibraryAnnotations.cs**
- `namespace QuickClip.Web`
- `class WebLibraryAnnotations`

**src\QuickClip\Web\WebLibraryImport.cs**
- `namespace QuickClip.Web`
- `class WebLibraryImport`

**src\QuickClip\Web\WebSettingsService.cs**
- `namespace QuickClip.Web`
- `class WebSettingsService`

**src\QuickClip\Web\WebThumbnailRoute.cs**
- `namespace QuickClip.Web`
- `class WebThumbnailRoute`

**src\QuickClip.Capture\Api.cpp**
- `namespace qc`

**src\QuickClip.Capture\Audio.cpp**
- `namespace qc`

**src\QuickClip.Capture\Audio.h**
- `struct SwrContext`
- `struct QcEndpointStatus`
- `struct QcAudioSignal`
- `struct Cursor`
- `void Add(Cursor& cursor, const float* data, uint32_t frames, int64_t timeUs)`
- `void Take(int64_t upTo, std::vector<float>& out)`
- `int64_t Position() const`
- `int64_t NonzeroBlocks() const`
- `int64_t LateFrames() const`
- `int64_t OverlapFrames() const`
- `int64_t AheadFrames() const`
- `int64_t MinClockDrift() const`
- `int64_t MaxClockDrift() const`
- `int64_t LastClockDrift() const`
- `int64_t ClockReanchors() const`
- `float MaxPeak() const`
- `enum class`
- `inline const char* IsolatedAudioGraphRefusal(bool endpointMode, bool splitChat, bool splitMusic)`
- `inline bool AllowsProcessEndpointFallback(SourceKind kind, bool isolated, HRESULT result)`
- `class ProcessAudioLease`
- `enum class`
- `float AudioPacketPeak(const float* samples, size_t count)`
- `struct AudioLevels`
- `AudioLevels MeasureAudioLevels(const float* samples, size_t count)`
- `bool PerAppCaptureAvailable()`
- `constexpr int ProcessLoopbackChannels = 8`
- `constexpr DWORD ProcessLoopbackChannelMask = 0x63F`
- `void DownmixSurround71ToStereo(const float* surround, uint32_t frames, float* stereo)`
- `struct ProcessLoopbackProbe`
- `ProcessLoopbackProbe TestProcessLoopback(DWORD pid, bool include, int milliseconds, float amplitude)`
- `int DefaultOutputRate()`
- `class LegacyMicEndpointClaims`
- `AudioSource(const AudioSource&) = delete`
- `QcEndpointStatus Status() const; QcAudioSignal SignalStatus() const; /// Diagnostics: packet arrival minus the end of its capture timestamp (us): min, max, last. std::array<int64_t, 3> ArrivalLagUs() const`
- `bool TestFinished() const`
- `HRESULT CaptureOnce(ULONGLONG deadline, bool& receivedPacket)`
- `HRESULT CaptureStream(ULONGLONG deadline, bool& receivedPacket)`
- `bool ProcessCurrent() const`
- `SourceKind kind_`
- `DWORD pid_`
- `int rate_`
- `bool endpointFallbackLogged_ = false`
- `const int track_`
- `const bool logSignal_`
- `const DWORD testDurationMs_`
- `void PlayTestNoise(int milliseconds, float amplitude)`
- `class AudioEncoder`
- `const int frameSize = ctx_->frame_size`
- `size_t offset = 0`
- `const float* src = pending_.data() + offset`

**src\QuickClip.Capture\CameraCapture.cpp**
- `namespace qc`

**src\QuickClip.Capture\CameraCapture.h**
- `struct QcCameraLayout`
- `using QcCameraDeviceCallback = void(__stdcall*)(const wchar_t* id, const wchar_t* name)`
- `namespace qc`

**src\QuickClip.Capture\CameraOverlay.cpp**
- `namespace qc`

**src\QuickClip.Capture\CameraOverlay.h**
- `namespace qc`

**src\QuickClip.Capture\Common.h**
- `#define WIN32_LEAN_AND_MEAN`
- `#define NOMINMAX`

**src\QuickClip.Capture\DiscordDwmHost.cpp**
- `namespace qc`

**src\QuickClip.Capture\DiscordDwmHost.h**
- `namespace qc`

**src\QuickClip.Capture\DiscordLayout.h**
- `inline constexpr int DiscordMaxPopouts = 4`
- `inline constexpr int DiscordMaxSources = DiscordMaxPopouts + 1`
- `inline constexpr int DiscordMaxDimension = 4096`
- `inline constexpr int DiscordMaxSourceDimension = 8192`
- `inline constexpr int64_t DiscordSourcePixelBudget = 16000000`
- `inline constexpr int DiscordCanvasPixelBudget = 2560 * 1080`
- `inline constexpr int DiscordMainWidthMinimum = 60`
- `inline constexpr int DiscordMainWidthMaximum = 85`
- `inline constexpr int DiscordMainWidthDefault = 75`
- `inline constexpr int64_t DiscordFrameLifetime = 2 * 10000000LL`
- `enum class`
- `inline constexpr DiscordWindowRole ClassifyDiscordWindowStyle(bool chromeClass, uint64_t style, uint64_t extended)`
- `inline constexpr int DiscordStandardWidth(int height)`
- `inline constexpr int DiscordMaximumWidth(int height)`
- `inline bool DiscordSourceFitsBudget(int width, int height, int64_t pixelBudget)`
- `struct DiscordRect`
- `struct DiscordViewport`
- `enum class`
- `enum class`
- `inline constexpr DiscordEmptyFrame PlanDiscordEmptyFrame(bool starting, bool anyVisible)`
- `struct DiscordLayout`
- `inline DiscordRect DiscordCell(DiscordRect r, int column, int columns, int row, int rows)`
- `inline DiscordLayout PlanDiscordLayout(int width, int height, bool allowWide, int mainWidth, int mainSlot, int mask)`

**src\QuickClip.Capture\DiscordPlaceholder.cpp**
- `namespace qc`

**src\QuickClip.Capture\DiscordPlaceholder.h**
- `namespace qc`

**src\QuickClip.Capture\DiscordSource.cpp**
- `namespace qc`

**src\QuickClip.Capture\DiscordSource.h**
- `namespace qc`
- `struct DiscordFrameLayout`
- `DiscordLayoutType type = DiscordLayoutType::Placeholder`
- `DiscordViewport crop`
- `bool SameComposition(const DiscordFrameLayout& other) const`
- `struct DiscordOptions`
- `bool SameDiscordOwner(const QcGameWindow& a, const QcGameWindow& b)`
- `bool DiscordDisplayCurrent(const QcGameWindow& owner)`
- `bool DiscordGrantCurrent(int64_t grantUntil)`
- `bool DiscordOwnerCurrent(const QcGameWindow& owner, HANDLE process)`
- `bool DiscordWindowEligible(HWND window)`
- `bool DiscordWindowRetainable(HWND window)`
- `bool DiscordWindowDrawable(HWND window)`
- `bool ValidateDiscordGroup(const QcGameWindow* windows, int count, HWND main, const std::vector<QcGameWindow>& retained =`
- `bool VerifyDiscordPublishers(const QcGameWindow* windows, int count, const std::vector<QcGameWindow>& verified =`

**src\QuickClip.Capture\Engine.cpp**
- `namespace qc`

**src\QuickClip.Capture\Engine.h**
- `struct QcCameraLayout`
- `namespace qc`
- `namespace qc`

**src\QuickClip.Capture\GpuScale.cpp**
- `namespace qc`

**src\QuickClip.Capture\GpuScale.h**
- `namespace qc`

**src\QuickClip.Capture\GroupCapture.cpp**
- `namespace qc`

**src\QuickClip.Capture\GroupCapture.h**
- `namespace qc`

**src\QuickClip.Capture\IsolatedAudioPlan.cpp**
- `namespace qc`

**src\QuickClip.Capture\IsolatedAudioPlan.h**
- `namespace qc`

**src\QuickClip.Capture\ObsConsumerPacing.h**
- `namespace qc`

**src\QuickClip.Capture\ObsContentHealth.h**
- `namespace qc`

**src\QuickClip.Capture\ObsContentSampler.h**
- `namespace qc`

**src\QuickClip.Capture\ObsContentSnapshot.h**
- `struct QcObsContentHealth`
- `namespace qc`
- `bool Read(QcObsContentHealth& out, int64_t sessionNow, int64_t sourceNow, int32_t generationNow, int64_t now) const noexcept`

**src\QuickClip.Capture\ObsDisplayAuthority.h**
- `enum class`
- `enum class ObsFrameGate : uint8_t`
- `explicit ObsDisplayAuthority(std::vector<ObsDisplayGrantEntry> grants) : grants_(std::move(grants))`
- `ObsDisplayAuthority(const ObsDisplayAuthority&) = delete`
- `void SetGrants(std::vector<ObsDisplayGrantEntry> grants)`
- `const std::vector<ObsDisplayGrantEntry>& Grants() const noexcept`
- `const HMONITOR monitor = probe_.MonitorOf(window)`
- `ObsDisplayVerdict verdict = ObsDisplayVerdict::Unavailable`
- `const ObsDisplayGrantEntry* grant = nullptr`
- `const auto& candidate : grants_) if (_wcsicmp(candidate.device.c_str(), device.c_str()) == 0)`

**src\QuickClip.Capture\ObsTransportLease.h**
- `namespace qc`
- `ObsTransportLease(HANDLE producer, HANDLE source, HANDLE revoked, const ObsNtGrantV1& grant, uint32_t sharedTexture, const wchar_t* device, const wchar_t* identity, const wchar_t* const* displays, int displayCount) : window(grant.window), adapter`
- `DWORD pid = 0`
- `bool Refresh(uint64_t captured) noexcept`
- `void Revoke() noexcept`
- `bool Ended() const noexcept`
- `bool Claim() noexcept`
- `HANDLE Resource() const noexcept`
- `uint32_t SharedTexture() const noexcept`
- `bool Matches(const QcGameWindow& game, const wchar_t* device, const wchar_t* identity, UINT w, UINT h) const noexcept`
- `ObsDisplayVerdict VerifyDisplay() const`
- `bool DisplayCurrent() const`
- `bool DisplayCached() const`
- `bool DisplayTransientExpired() const`
- `ObsFrameGate FrameGate(uint64_t& nextSelfVerifyMs) const`
- `const QcGameWindow window`
- `const LUID adapter`
- `const UINT width, height`
- `const std::wstring displayDevice, displayIdentity`
- `bool SetDisplayGrants(const wchar_t* const* values, int count)`

**src\QuickClip.Capture\RecordingPreviewTap.h**
- `struct Identity`
- `const double scale = std::min(1., static_cast<double>(Edge) / std::max(w, h))`
- `int Open(int64_t token, Identity source, uint64_t now = GetTickCount64())`
- `int Dismiss(int64_t token, uint64_t now = GetTickCount64())`
- `int Read(int64_t token, uint8_t* destination, int capacity, int* info, uint64_t now = GetTickCount64())`
- `void Release(int64_t token)`
- `void Revoke()`
- `void Expire(uint64_t now = GetTickCount64())`
- `bool IsSampling() const noexcept`
- `void Sample(AVFrame* frame, Identity source) noexcept`
- `RecordingPreviewTap tap`
- `const auto [width,height] = Dimensions(w,h)`
- `D3D11_VIDEO_PROCESSOR_CONTENT_DESC content`
- `UINT in = 0, out = 0`
- `D3D11_TEXTURE2D_DESC outputDesc`
- `D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC view`
- `RECT src`
- `void ExpireLocked(uint64_t now)`
- `void FreeLocked()`
- `void FailLocked()`
- `void ClearLocked()`
- `int64_t token_ = 0, lastToken_ = 0`

**src\QuickClip.Capture\ReplayUnion.cpp**
- `void qc::WriteReplayUnionProof(const wchar_t* path, int64_t session, int64_t epoch, int64_t startUs, const std::vector<PacketRing::Entry>& packets, const std::vector<AVRational>& bases, const ReplayUnionAudioHistory& history) noexcept`

**src\QuickClip.Capture\ReplayUnion.h**
- `namespace qc`

**src\QuickClip.Capture\VoiceTap.h**
- `namespace qc`

**src\QuickClip.ObsHost\CooperativeProducer\Producer.cpp**
- `#define MUNINN_PRODUCER_BUILD`
- `namespace muninn::producer`

**src\QuickClip.ObsHost\CooperativeProducer\Producer.h**
- `namespace muninn::producer`
- `struct Frame`
- `uint32_t width = 0`
- `uint32_t height = 0`
- `uint32_t reserved = 0`
- `MUNINN_PRODUCER_API Session* Start(const Grant& grant, ID3D11Texture2D* source) noexcept`
- `MUNINN_PRODUCER_API Result`

**src\QuickClip.ObsHost\CooperativeProducer\README.md**
- `# Cooperative NT producer and broker integration`

**src\QuickClip.ObsHost\ObsExactSelector.cs**
- `namespace QuickClip.ObsHost`
- `class ObsExactSelector`

**src\QuickClip.ObsHost\ObsGamePlaceholder.cs**
- `namespace QuickClip.ObsHost`

**src\QuickClip.ObsHost\ObsGameScene.cs**
- `namespace QuickClip.ObsHost`
- `struct Vec2`
- `class ObsHookSignals`

**src\QuickClip.ObsHost\ObsHookTarget.cs**
- `namespace QuickClip.ObsHost`
- `class ObsHookTarget`

**src\QuickClip.ObsHost\ObsPrivateGameTrial.cs**
- `namespace QuickClip.ObsHost`
- `class ObsPrivateGameTrial`
- `class Lease`

**src\QuickClip.ObsHost\ObsPrivateInitLayout.cs**
- `namespace QuickClip.ObsHost`
- `class ObsPrivateInitLayout`
- `struct AttributeTagInfo`

**src\QuickClip.ObsHost\ObsProducerPacing.cs**
- `namespace QuickClip.ObsHost`
- `class ObsProducerPacing`

**src\QuickClip.ObsHost\ObsSceneNtPublisher.cs**
- `namespace QuickClip.ObsHost`

**src\QuickClip.ObsHost\ObsSharedFrame.cs**
- `namespace QuickClip.ObsHost`
- `enum FrameStage`
- `enum Publication`
- `struct Vec4`

**src\QuickClip.ObsHost\ObsTrialPins.cs**
- `namespace QuickClip.ObsHost`

**src\QuickClip.ObsHost\Program.cs**
- `namespace QuickClip.ObsHost`
- `struct ObsVideoInfo`
- `struct ObsAudioInfo`
- `struct ModuleApi`
- `struct Libobs`

**src\QuickClip.ShellExt\ShellExt.cpp**
- `IFACEMETHODIMP GetIcon(IShellItemArray*, PWSTR* icon) override`
- `IFACEMETHODIMP GetToolTip(IShellItemArray*, PWSTR* tip) override`
- `IFACEMETHODIMP GetCanonicalName(GUID* guid) override`
- `IFACEMETHODIMP GetState(IShellItemArray*, BOOL, EXPCMDSTATE* state) override`
- `IFACEMETHODIMP GetFlags(EXPCMDFLAGS* flags) override`
- `IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** commands) override`
- `IFACEMETHODIMP Invoke(IShellItemArray* items, IBindCtx*) override`
- `STDAPI DllGetClassObject(REFCLSID clsid, REFIID riid, void** instance)`
- `STDAPI DllCanUnloadNow()`
- `BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID)`

**tests\Native\AvSyncFixture.cpp**
- `#define WIN32_LEAN_AND_MEAN`
- `#define NOMINMAX`
- `int wmain(int argc, wchar_t** argv)`

**tests\Native\DiscordCompanionHost.cpp**
- `int main()`

**tests\Native\DiscordLayoutTests.cpp**
- `int main()`

**tests\Native\LegacyMicEndpointTests.cpp**
- `int main()`

**tests\Native\ObsConsumerPacingTests.cpp**
- `int main()`

**tests\Native\ObsContentHealthTests.cpp**
- `#define WIN32_LEAN_AND_MEAN`
- `#define NOMINMAX`
- `int main()`

**tests\Native\ObsContentSnapshotTests.cpp**
- `int main()`

**tests\Native\ObsDisplayAuthorityTests.cpp**
- `int main()`

**tests\Native\ObsWgcMotionProbe.cpp**
- `#define WIN32_LEAN_AND_MEAN`
- `#define NOMINMAX`
- `struct ProcessHandle`
- `struct CaptureSession`
- `int wmain(int argc,wchar_t** argv)`

**tests\QuickClip.Tests\AcceptanceGalleryProjectionTests.cs**
- `namespace QuickClip.Tests`
- `class AcceptanceGalleryProjectionTests`

**tests\QuickClip.Tests\AcceptanceGameDetailsTests.cs**
- `namespace QuickClip.Tests`
- `class AcceptanceGameDetailsTests`

**tests\QuickClip.Tests\AcceptanceKeycapRenderTests.cs**
- `namespace QuickClip.Tests`
- `class AcceptanceKeycapRenderTests`

**tests\QuickClip.Tests\AddedSoundTests.cs**
- `namespace QuickClip.Tests`
- `class SoundPlacementTests`
- `class AddedSoundTests`

**tests\QuickClip.Tests\AnimatedRevealTests.cs**
- `namespace QuickClip.Tests`
- `class AnimatedRevealTests`

**tests\QuickClip.Tests\AppVolumeTests.cs**
- `namespace QuickClip.Tests`
- `class AppVolumeTests`

**tests\QuickClip.Tests\AudioRoutingPersistenceTests.cs**
- `namespace QuickClip.Tests`
- `class AudioRoutingPersistenceCollection`
- `class AudioRoutingPersistenceTests`

**tests\QuickClip.Tests\AudioRoutingTests.cs**
- `namespace QuickClip.Tests`
- `class AudioRoutingTests`

**tests\QuickClip.Tests\AudioRoutingTransactionTests.cs**
- `namespace QuickClip.Tests`
- `class AudioRoutingTransactionTests`

**tests\QuickClip.Tests\AudioSourcePlanTests.cs**
- `namespace QuickClip.Tests`
- `class AudioSourcePlanTests`

**tests\QuickClip.Tests\AutomaticRemuxAdmissionTests.cs**
- `namespace QuickClip.Tests`
- `class AutomaticRemuxAdmissionTests`

**tests\QuickClip.Tests\AvSyncOracle.cs**
- `namespace QuickClip.Tests`
- `class AvSyncOracle`
- `class FixtureLog`

**tests\QuickClip.Tests\AvSyncOracleTests.cs**
- `namespace QuickClip.Tests`
- `class AvSyncOracleTests`

**tests\QuickClip.Tests\BackgroundActivityTests.cs**
- `namespace QuickClip.Tests`
- `class BackgroundActivityTests`

**tests\QuickClip.Tests\BetaLibraryPresentationTests.cs**
- `namespace QuickClip.Tests`
- `class BetaLibraryPresentationTests`
- `class Scratch`

**tests\QuickClip.Tests\BetaOwnerWave1Contracts.cs**
- `namespace QuickClip.Tests`
- `class BetaOwnerWave1Contracts`

**tests\QuickClip.Tests\BetaRecordingPolicyTests.cs**
- `namespace QuickClip.Tests`
- `class BetaRecordingPolicyTests`

**tests\QuickClip.Tests\BetaUiLifecycleTests.cs**
- `namespace QuickClip.Tests`
- `class BetaUiLifecycleTests`

**tests\QuickClip.Tests\C35OwnerUiGeometryTests.cs**
- `namespace QuickClip.Tests`
- `class C35OwnerUiGeometryTests`

**tests\QuickClip.Tests\C38OverlapRecoveryTests.cs**
- `namespace QuickClip.Tests`
- `class C38OverlapRecoveryTests`

**tests\QuickClip.Tests\CameraPlacementTests.cs**
- `namespace QuickClip.Tests`
- `class CameraPlacementTests`

**tests\QuickClip.Tests\CameraSettingsTests.cs**
- `namespace QuickClip.Tests`
- `class CameraSettingsTests`

**tests\QuickClip.Tests\CaptureAlertPolicyTests.cs**
- `namespace QuickClip.Tests`
- `class CaptureAlertPolicyTests`
- `class Clock`

**tests\QuickClip.Tests\CaptureEngineTests.cs**
- `namespace QuickClip.Tests`
- `class CaptureEngineTests`
- `struct OwnedWindowRect`
- `class TestWindow`

**tests\QuickClip.Tests\CaptureHealthSignalTests.cs**
- `namespace QuickClip.Tests`
- `class CaptureHealthSignalTests`

**tests\QuickClip.Tests\CapturePolicyTests.cs**
- `namespace QuickClip.Tests`
- `class CapturePolicyTests`

**tests\QuickClip.Tests\CaptureRecoveryPolicyTests.cs**
- `namespace QuickClip.Tests`
- `class CaptureRecoveryPolicyTests`

**tests\QuickClip.Tests\CaptureSourcePolicyTests.cs**
- `namespace QuickClip.Tests`
- `class CaptureSourcePolicyTests`

**tests\QuickClip.Tests\CatalogExecutableApprovalTests.cs**
- `namespace QuickClip.Tests`
- `class CatalogExecutableApprovalTests`

**tests\QuickClip.Tests\CatalogSourceMutationTests.cs**
- `namespace QuickClip.Tests`
- `class CatalogSourceMutationTests`
- `class Scratch`

**tests\QuickClip.Tests\ClipAnnotationActionsTests.cs**
- `namespace QuickClip.Tests`
- `class ClipAnnotationActionsTests`

**tests\QuickClip.Tests\ClipDeletionTests.cs**
- `namespace QuickClip.Tests`
- `class ClipDeletionTests`

**tests\QuickClip.Tests\ClipDetailsAutosaveTests.cs**
- `namespace QuickClip.Tests`
- `class ClipDetailsAutosaveTests`
- `class CanonicalStore`

**tests\QuickClip.Tests\ClipDetailsEditorClearTests.cs**
- `namespace QuickClip.Tests`
- `class ClipDetailsEditorClearTests`

**tests\QuickClip.Tests\ClipDetailsTests.cs**
- `namespace QuickClip.Tests`
- `class ClipDetailsTests`

**tests\QuickClip.Tests\ClipEditDraftTests.cs**
- `namespace QuickClip.Tests`
- `class ClipEditDraftTests`

**tests\QuickClip.Tests\ClipFeedbackTests.cs**
- `namespace QuickClip.Tests`
- `class ClipFeedbackTests`

**tests\QuickClip.Tests\ClipNamingTests.cs**
- `namespace QuickClip.Tests`
- `class ClipNamingTests`
- `class TempFiles`

**tests\QuickClip.Tests\ClipOverlayDurationTests.cs**
- `namespace QuickClip.Tests`
- `class ClipOverlayDurationTests`

**tests\QuickClip.Tests\ClipSoundTests.cs**
- `namespace QuickClip.Tests`
- `class ClipSoundTests`

**tests\QuickClip.Tests\CustomNotificationSoundTests.cs**
- `namespace QuickClip.Tests`
- `class CustomNotificationSoundTests`

**tests\QuickClip.Tests\DesktopCapturePolicyTests.cs**
- `namespace QuickClip.Tests`
- `class DesktopCapturePolicyTests`

**tests\QuickClip.Tests\DevelopmentDiagnosticsTests.cs**
- `namespace QuickClip.Tests`
- `class DevelopmentDiagnosticsTests`

**tests\QuickClip.Tests\DiagnosticSessionTests.cs**
- `namespace QuickClip.Tests`
- `class DiagnosticSessionTests`
- `class Clock`
- `class ClockTimer`

**tests\QuickClip.Tests\DiscordDisplayAuthorizationTests.cs**
- `namespace QuickClip.Tests`
- `class DiscordDisplayAuthorizationTests`

**tests\QuickClip.Tests\DiscordGroupPolicyTests.cs**
- `namespace QuickClip.Tests`
- `class DiscordGroupPolicyTests`
- `class ProbeClock`
- `class PublicationFiles`

**tests\QuickClip.Tests\DiscordLayoutSettingsTests.cs**
- `namespace QuickClip.Tests`
- `class DiscordLayoutSettingsTests`

**tests\QuickClip.Tests\DiscordMinimizedCaptureSourceTests.cs**
- `namespace QuickClip.Tests`
- `class DiscordMinimizedCaptureSourceTests`

**tests\QuickClip.Tests\DiscordReplayLayoutTests.cs**
- `namespace QuickClip.Tests`
- `class DiscordReplayLayoutTests`

**tests\QuickClip.Tests\DisplayAndFeedbackAuditTests.cs**
- `namespace QuickClip.Tests`
- `class DisplayAndFeedbackAuditTests`
- `class DisplayDefaultDiskPersistenceTests`

**tests\QuickClip.Tests\DisplaySelectionTests.cs**
- `namespace QuickClip.Tests`
- `class DisplaySelectionTests`

**tests\QuickClip.Tests\EditorPartsTests.cs**
- `namespace QuickClip.Tests`
- `class EditorPartsTests`

**tests\QuickClip.Tests\EditorPlaybackTests.cs**
- `namespace QuickClip.Tests`
- `class EditorPlaybackTests`

**tests\QuickClip.Tests\EditorPreviewInitializationTests.cs**
- `namespace QuickClip.Tests`
- `class EditorPreviewInitializationTests`

**tests\QuickClip.Tests\EditorRangeExportSpanTests.cs**
- `namespace QuickClip.Tests`
- `class EditorRangeExportSpanTests`

**tests\QuickClip.Tests\EditorRetentionDiagnosticsTests.cs**
- `namespace QuickClip.Tests`
- `class EditorRetentionDiagnosticsTests`

**tests\QuickClip.Tests\EditorSourceTests.cs**
- `namespace QuickClip.Tests`
- `class EditorSourceTests`

**tests\QuickClip.Tests\EditorTimelineInteractionTests.cs**
- `namespace QuickClip.Tests`
- `class EditorTimelineInteractionTests`

**tests\QuickClip.Tests\EncoderAvailabilityDispatcherTests.cs**
- `namespace QuickClip.Tests`
- `class EncoderAvailabilityDispatcherTests`
- `class NonPumpingContext`

**tests\QuickClip.Tests\EndpointAudioTests.cs**
- `namespace QuickClip.Tests`
- `class EndpointAudioTests`

**tests\QuickClip.Tests\EpicManifestTests.cs**
- `namespace QuickClip.Tests`
- `class EpicManifestTests`

**tests\QuickClip.Tests\ExploreEditorHiddenTests.cs**
- `namespace QuickClip.Tests`
- `class ExploreEditorHiddenTests`
- `class Geometry`

**tests\QuickClip.Tests\ExploreIndependentQualificationTests.cs**
- `namespace QuickClip.Tests`
- `class ExploreIndependentQualificationTests`
- `class DetachedKeySource`

**tests\QuickClip.Tests\ExploreRecordingPolicyTests.cs**
- `namespace QuickClip.Tests`
- `class ExploreRecordingPolicyTests`

**tests\QuickClip.Tests\ExportTests.cs**
- `namespace QuickClip.Tests`
- `class ExportTests`

**tests\QuickClip.Tests\ExternalPlayerTests.cs**
- `namespace QuickClip.Tests`
- `class ExternalPlayerTests`

**tests\QuickClip.Tests\FB1203ReorderTests.cs**
- `namespace QuickClip.Tests`
- `class FB1203ReorderTests`
- `class GeometryFixture`

**tests\QuickClip.Tests\FeedbackAssetDecodeTests.cs**
- `namespace QuickClip.Tests`
- `class FeedbackAssetDecodeTests`

**tests\QuickClip.Tests\FeedbackRendererTests.cs**
- `namespace QuickClip.Tests`
- `class FeedbackRendererTests`

**tests\QuickClip.Tests\FriendlyDurationTests.cs**
- `namespace QuickClip.Tests`
- `class FriendlyDurationTests`

**tests\QuickClip.Tests\FrontendWindowAcceptanceTests.cs**
- `namespace QuickClip.Tests`
- `class FrontendWindowAcceptanceTests`
- `class ThemeTestApp`

**tests\QuickClip.Tests\GalleryChronologyTests.cs**
- `namespace QuickClip.Tests`
- `class GalleryChronologyTests`

**tests\QuickClip.Tests\GalleryDayFeedTests.cs**
- `namespace QuickClip.Tests`
- `class GalleryDayFeedTests`

**tests\QuickClip.Tests\GalleryDiskFolderTests.cs**
- `namespace QuickClip.Tests`
- `class GalleryDiskFolderTests`

**tests\QuickClip.Tests\GalleryFolderSortTests.cs**
- `namespace QuickClip.Tests`
- `class GalleryFolderSortTests`

**tests\QuickClip.Tests\GalleryHoverLifetimeTests.cs**
- `namespace QuickClip.Tests`
- `class GalleryHoverLifetimeTests`
- `class OldChain`

**tests\QuickClip.Tests\GalleryMetadataAutosaveTests.cs**
- `namespace QuickClip.Tests`
- `class GalleryMetadataAutosaveTests`
- `class SavedDrafts`

**tests\QuickClip.Tests\GalleryMultiTagFilterTests.cs**
- `namespace QuickClip.Tests`
- `class GalleryMultiTagFilterTests`

**tests\QuickClip.Tests\GalleryPreviewTests.cs**
- `namespace QuickClip.Tests`
- `class GalleryPreviewTests`

**tests\QuickClip.Tests\GalleryZoomTests.cs**
- `namespace QuickClip.Tests`
- `class GalleryZoomCollection`
- `class GalleryZoomTests`

**tests\QuickClip.Tests\GameCaptureRoutingTests.cs**
- `namespace QuickClip.Tests`
- `class GameCaptureRoutingTests`
- `class Rig`
- `class ContentRig`

**tests\QuickClip.Tests\GameCatalogIndexTests.cs**
- `namespace QuickClip.Tests`
- `class GameCatalogIndexTests`
- `class TestClock`

**tests\QuickClip.Tests\GameCatalogTests.cs**
- `namespace QuickClip.Tests`
- `class GameCatalogTests`
- `class CancelOnProgress`

**tests\QuickClip.Tests\GameClipPathsAndTModLoaderTests.cs**
- `namespace QuickClip.Tests`
- `class GameClipPathsAndTModLoaderTests`
- `class TemporaryDirectory`

**tests\QuickClip.Tests\GameDiscoveryActivationTests.cs**
- `namespace QuickClip.Tests`
- `class GameDiscoveryActivationTests`

**tests\QuickClip.Tests\GameDiscoveryCoordinatorTests.cs**
- `namespace QuickClip.Tests`
- `class GameDiscoveryCoordinatorTests`

**tests\QuickClip.Tests\GameDiscoveryCountTests.cs**
- `namespace QuickClip.Tests`
- `class GameDiscoveryCountTests`

**tests\QuickClip.Tests\GameObservationTests.cs**
- `namespace QuickClip.Tests`
- `class GameObservationTests`

**tests\QuickClip.Tests\GameRecordingProfileTests.cs**
- `namespace QuickClip.Tests`
- `class GameRecordingProfileTests`

**tests\QuickClip.Tests\GamesSettingsViewTests.cs**
- `namespace QuickClip.Tests`
- `class GamesSettingsViewTests`

**tests\QuickClip.Tests\GogDiscoveryTests.cs**
- `namespace QuickClip.Tests`
- `class GogDiscoveryTests`

**tests\QuickClip.Tests\GuidedSetupRenderTests.cs**
- `namespace QuickClip.Tests`
- `class GuidedSetupRenderTests`

**tests\QuickClip.Tests\InterfaceScaleTests.cs**
- `namespace QuickClip.Tests`
- `class InterfaceScaleTests`

**tests\QuickClip.Tests\IsolatedAudioPlanV1Tests.cs**
- `namespace QuickClip.Tests`
- `class IsolatedAudioPlanV1Tests`

**tests\QuickClip.Tests\IsolatedAudioPrerequisiteTests.cs**
- `namespace QuickClip.Tests`
- `class IsolatedAudioPrerequisiteTests`

**tests\QuickClip.Tests\JobStorageBannerTests.cs**
- `namespace QuickClip.Tests`
- `class JobStorageBannerTests`

**tests\QuickClip.Tests\LauncherDiscoveryTests.cs**
- `namespace QuickClip.Tests`
- `class LauncherDiscoveryTests`

**tests\QuickClip.Tests\LegacyMicrophoneStartupPlanTests.cs**
- `namespace QuickClip.Tests`
- `class LegacyMicrophoneStartupPlanTests`

**tests\QuickClip.Tests\LibraryCollectionTests.cs**
- `namespace QuickClip.Tests`
- `class LibraryCollectionTests`
- `class Fixture`

**tests\QuickClip.Tests\LibraryGalleryTests.cs**
- `namespace QuickClip.Tests`
- `class LibraryGalleryTests`

**tests\QuickClip.Tests\LibraryGameStatisticsTests.cs**
- `namespace QuickClip.Tests`
- `class LibraryGameStatisticsTests`

**tests\QuickClip.Tests\LibraryIndexTests.cs**
- `namespace QuickClip.Tests`
- `class LibraryIndexTests`

**tests\QuickClip.Tests\LibraryMetadataIsolationTests.cs**
- `namespace QuickClip.Tests`
- `class LibraryMetadataIsolationTests`

**tests\QuickClip.Tests\LibraryMutationIsolationTests.cs**
- `namespace QuickClip.Tests`
- `class LibraryMutationIsolationTests`

**tests\QuickClip.Tests\LibraryNewBadgeTests.cs**
- `namespace QuickClip.Tests`
- `class LibraryNewBadgeTests`
- `class NativeLibraryNewBadgeTests`

**tests\QuickClip.Tests\LibraryRemuxTests.cs**
- `namespace QuickClip.Tests`
- `class LibraryRemuxTests`

**tests\QuickClip.Tests\LibrarySourceIsolationTests.cs**
- `namespace QuickClip.Tests`
- `class LibrarySourceIsolationTests`

**tests\QuickClip.Tests\LibraryTagManagementTests.cs**
- `namespace QuickClip.Tests`
- `class LibraryTagManagementTests`
- `class Fixture`

**tests\QuickClip.Tests\LiveFreshDefaultsTests.cs**
- `namespace QuickClip.Tests`
- `class LiveFreshDefaultsTests`

**tests\QuickClip.Tests\LiveIndependentQualificationTests.cs**
- `namespace QuickClip.Tests`
- `class LiveIndependentQualificationTests`

**tests\QuickClip.Tests\LogTests.cs**
- `namespace QuickClip.Tests`
- `class LogTests`

**tests\QuickClip.Tests\LogicTests.cs**
- `namespace QuickClip.Tests`
- `class CropTests`
- `class TimelineTests`
- `class FormatTests`

**tests\QuickClip.Tests\ManagedLibraryAreaTests.cs**
- `namespace QuickClip.Tests`
- `class ManagedLibraryAreaTests`
- `class ManagedLibrarySettingsTests`

**tests\QuickClip.Tests\ManagedLibraryControlTests.cs**
- `namespace QuickClip.Tests`
- `class ManagedLibraryControlTests`

**tests\QuickClip.Tests\ManagedReplayStorageTests.cs**
- `namespace QuickClip.Tests`
- `class ManagedReplayStorageTests`

**tests\QuickClip.Tests\ManualGameInputTests.cs**
- `namespace QuickClip.Tests`
- `class ManualGameInputTests`

**tests\QuickClip.Tests\MediaFixture.cs**
- `namespace QuickClip.Tests`
- `class MediaFixture`
- `class MediaCollection`

**tests\QuickClip.Tests\MediaJobsTests.cs**
- `namespace QuickClip.Tests`
- `class MediaJobsTests`

**tests\QuickClip.Tests\MediaRemuxTests.cs**
- `namespace QuickClip.Tests`
- `class MediaRemuxTests`

**tests\QuickClip.Tests\MediaTransportTests.cs**
- `namespace QuickClip.Tests`
- `class MediaTransportTests`

**tests\QuickClip.Tests\MemoryRetentionTests.cs**
- `namespace QuickClip.Tests`
- `class ExclusiveResourceSamplingCollection`
- `class MemoryRetentionTests`

**tests\QuickClip.Tests\MenuPackageTests.cs**
- `namespace QuickClip.Tests`
- `class MenuPackageTests`

**tests\QuickClip.Tests\MicrophoneIndicatorSignalTests.cs**
- `namespace QuickClip.Tests`
- `class MicrophoneIndicatorSignalTests`

**tests\QuickClip.Tests\MicrophoneSampleWaveTests.cs**
- `namespace QuickClip.Tests`
- `class MicrophoneSampleWaveTests`

**tests\QuickClip.Tests\MicrophoneSignalTests.cs**
- `namespace QuickClip.Tests`
- `class MicrophoneSignalTests`

**tests\QuickClip.Tests\MkvGalleryCacheTests.cs**
- `namespace QuickClip.Tests`
- `class MkvGalleryCacheTests`

**tests\QuickClip.Tests\ModalDialogTests.cs**
- `namespace QuickClip.Tests`
- `class ModalDialogTests`

**tests\QuickClip.Tests\MontagePreviewMediaTests.cs**
- `namespace QuickClip.Tests`
- `class MontagePreviewMediaTests`

**tests\QuickClip.Tests\MotionBlurTests.cs**
- `namespace QuickClip.Tests`
- `class MotionBlurFilterTests`
- `class MotionBlurTests`

**tests\QuickClip.Tests\MpvSoftwarePreviewTests.cs**
- `namespace QuickClip.Tests`
- `class MpvSoftwarePreviewTests`

**tests\QuickClip.Tests\MultiRangeExportTests.cs**
- `namespace QuickClip.Tests`
- `class MultiRangeExportTests`

**tests\QuickClip.Tests\MultiRangeMetadataTests.cs**
- `namespace QuickClip.Tests`
- `class MultiRangeMetadataTests`

**tests\QuickClip.Tests\MuninnIdentityTests.cs**
- `namespace QuickClip.Tests`
- `class MuninnIdentityTests`

**tests\QuickClip.Tests\MuninnReleaseFeedTests.cs**
- `namespace QuickClip.Tests`
- `class MuninnReleaseFeedTests`
- `class Handler`
- `class Sink`

**tests\QuickClip.Tests\NativeActivityPanelTests.cs**
- `namespace QuickClip.Tests`
- `class NativeActivityPanelTests`

**tests\QuickClip.Tests\NativeAudioPreferencesTests.cs**
- `namespace QuickClip.Tests`
- `class NativeAudioPreferencesTests`

**tests\QuickClip.Tests\NativeAudioSourcesTests.cs**
- `namespace QuickClip.Tests`
- `class NativeAudioSourcesTests`
- `class DirectRoute`

**tests\QuickClip.Tests\NativeAudioTimelineTests.cs**
- `namespace QuickClip.Tests`
- `class NativeAudioTimelineTests`

**tests\QuickClip.Tests\NativeBannerSampleTests.cs**
- `namespace QuickClip.Tests`
- `class NativeBannerSampleTests`

**tests\QuickClip.Tests\NativeCameraTests.cs**
- `namespace QuickClip.Tests`
- `class NativeCameraTests`

**tests\QuickClip.Tests\NativeDiscordSettingsFinishTests.cs**
- `namespace QuickClip.Tests`
- `class NativeDiscordSettingsFinishTests`

**tests\QuickClip.Tests\NativeEditorGainControlTests.cs**
- `namespace QuickClip.Tests`
- `class NativeEditorGainControlTests`

**tests\QuickClip.Tests\NativeEditorScopeMediaTests.cs**
- `namespace QuickClip.Tests`
- `class NativeEditorScopeMediaTests`
- `class Geometry`

**tests\QuickClip.Tests\NativeEditorStemMediaTests.cs**
- `namespace QuickClip.Tests`
- `class NativeEditorStemMediaTests`
- `class RoutingEngine`

**tests\QuickClip.Tests\NativeExplorerDragOutTests.cs**
- `namespace QuickClip.Tests`
- `class NativeExplorerDragOutTests`

**tests\QuickClip.Tests\NativeFeedbackAdmissionTests.cs**
- `namespace QuickClip.Tests`
- `class NativeFeedbackAdmissionTests`
- `class RecordingHost`

**tests\QuickClip.Tests\NativeGainMathTests.cs**
- `namespace QuickClip.Tests`
- `class NativeGainMathTests`

**tests\QuickClip.Tests\NativeGalleryHoverIntegrationTests.cs**
- `namespace QuickClip.Tests`
- `class NativeGalleryHoverIntegrationTests`
- `class Scratch`

**tests\QuickClip.Tests\NativeGalleryLiveFeedbackTests.cs**
- `namespace QuickClip.Tests`
- `class NativeGalleryLiveFeedbackTests`

**tests\QuickClip.Tests\NativeGalleryMenuLifecycleTests.cs**
- `namespace QuickClip.Tests`
- `class NativeGalleryMenuLifecycleTests`

**tests\QuickClip.Tests\NativeGalleryOutputFirstPassTests.cs**
- `namespace QuickClip.Tests`
- `class NativeGalleryOutputFirstPassTests`

**tests\QuickClip.Tests\NativeGalleryRefreshTests.cs**
- `namespace QuickClip.Tests`
- `class NativeGalleryRefreshTests`

**tests\QuickClip.Tests\NativeGalleryStabilityTests.cs**
- `namespace QuickClip.Tests`
- `class NativeGalleryStabilityTests`

**tests\QuickClip.Tests\NativeGalleryVisualComparisonTests.cs**
- `namespace QuickClip.Tests`
- `class NativeGalleryVisualComparisonTests`

**tests\QuickClip.Tests\NativeGalleryWatcherTests.cs**
- `namespace QuickClip.Tests`
- `class NativeGalleryWatcherTests`

**tests\QuickClip.Tests\NativeGameClipRoutingTests.cs**
- `namespace QuickClip.Tests`
- `class NativeGameClipRoutingTests`

**tests\QuickClip.Tests\NativeGameOrganizationFirstPassTests.cs**
- `namespace QuickClip.Tests`
- `class NativeGameOrganizationFirstPassTests`

**tests\QuickClip.Tests\NativeGamePresentationWave4Tests.cs**
- `namespace QuickClip.Tests`
- `class NativeGamePresentationWave4Tests`

**tests\QuickClip.Tests\NativeGameProfileDialogTests.cs**
- `namespace QuickClip.Tests`
- `class NativeGameProfileDialogTests`
- `class Editor`

**tests\QuickClip.Tests\NativeGamesWorkspaceTests.cs**
- `namespace QuickClip.Tests`
- `class NativeGamesWorkspaceTests`

**tests\QuickClip.Tests\NativeInteractionOverlayTests.cs**
- `namespace QuickClip.Tests`
- `class NativeInteractionOverlayTests`

**tests\QuickClip.Tests\NativeLibraryDialogFeedbackTests.cs**
- `namespace QuickClip.Tests`
- `class NativeLibraryDialogFeedbackTests`

**tests\QuickClip.Tests\NativeManualGameActionsTests.cs**
- `namespace QuickClip.Tests`
- `class NativeManualGameActionsTests`

**tests\QuickClip.Tests\NativeMontageCompletionTests.cs**
- `namespace QuickClip.Tests`
- `class NativeMontageCompletionTests`

**tests\QuickClip.Tests\NativeMontageOverlayTests.cs**
- `namespace QuickClip.Tests`
- `class NativeMontageOverlayTests`

**tests\QuickClip.Tests\NativeNotificationPageTests.cs**
- `namespace QuickClip.Tests`
- `class NativeNotificationPageTests`
- `class FakeHost`
- `class SoundFixture`

**tests\QuickClip.Tests\NativeNotificationRichTests.cs**
- `namespace QuickClip.Tests`
- `class NativeNotificationRichTests`

**tests\QuickClip.Tests\NativeOverlapReviewTests.cs**
- `namespace QuickClip.Tests`
- `class NativeOverlapReviewTests`

**tests\QuickClip.Tests\NativeOverlayDialogSourceTests.cs**
- `namespace QuickClip.Tests`
- `class NativeOverlayDialogSourceTests`

**tests\QuickClip.Tests\NativeOverlayTests.cs**
- `namespace QuickClip.Tests`
- `class NativeOverlayTests`

**tests\QuickClip.Tests\NativeOwnerFeedbackTests.cs**
- `namespace QuickClip.Tests`
- `class NativeOwnerFeedbackTests`

**tests\QuickClip.Tests\NativePointerSliderTests.cs**
- `namespace QuickClip.Tests`
- `class NativePointerSliderTests`

**tests\QuickClip.Tests\NativePreviewGateTests.cs**
- `namespace QuickClip.Tests`
- `class NativePreviewGateTests`

**tests\QuickClip.Tests\NativeProjectClipChooserTests.cs**
- `namespace QuickClip.Tests`
- `class NativeProjectClipChooserTests`
- `class DetachedKeySource`

**tests\QuickClip.Tests\NativeRangeMathTests.cs**
- `namespace QuickClip.Tests`
- `class NativeRangeMathTests`

**tests\QuickClip.Tests\NativeRecorderIntegrationTests.cs**
- `namespace QuickClip.Tests`
- `class NativeRecorderIntegrationTests`

**tests\QuickClip.Tests\NativeRecorderSettingsWave2PersistenceTests.cs**
- `namespace QuickClip.Tests`
- `class NativeRecorderSettingsWave2PersistenceTests`

**tests\QuickClip.Tests\NativeRecorderSettingsWave2Tests.cs**
- `namespace QuickClip.Tests`
- `class NativeRecorderSettingsWave2Tests`

**tests\QuickClip.Tests\NativeRecordingFolderOverlayTests.cs**
- `namespace QuickClip.Tests`
- `class NativeRecordingFolderOverlayTests`

**tests\QuickClip.Tests\NativeRecordingPreviewPanelTests.cs**
- `namespace QuickClip.Tests`
- `class NativeRecordingPreviewPanelTests`

**tests\QuickClip.Tests\NativeRecoveryFeedbackTests.cs**
- `namespace QuickClip.Tests`
- `class NativeRecoveryFeedbackTests`

**tests\QuickClip.Tests\NativeResponsiveWaveTests.cs**
- `namespace QuickClip.Tests`
- `class NativeResponsiveWaveTests`

**tests\QuickClip.Tests\NativeRetainedReplayPreviewTests.cs**
- `namespace QuickClip.Tests`
- `class NativeRetainedReplayPreviewTests`

**tests\QuickClip.Tests\NativeSettingsAcceptanceRecTests.cs**
- `namespace QuickClip.Tests`
- `class NativeSettingsAcceptanceRecTests`

**tests\QuickClip.Tests\NativeSettingsPresentationTests.Camera.cs**
- `namespace QuickClip.Tests`
- `class NativeSettingsPresentationTests`
- `class CameraFixture`

**tests\QuickClip.Tests\NativeSettingsPresentationTests.Diagnostics.cs**
- `namespace QuickClip.Tests`
- `class NativeSettingsPresentationTests`

**tests\QuickClip.Tests\NativeSettingsPresentationTests.ExploreRecording.cs**
- `namespace QuickClip.Tests`
- `class NativeSettingsPresentationTests`

**tests\QuickClip.Tests\NativeSettingsPresentationTests.Rec05Journeys.cs**
- `namespace QuickClip.Tests`
- `class NativeSettingsPresentationTests`

**tests\QuickClip.Tests\NativeSettingsPresentationTests.SettingsCleanup.cs**
- `namespace QuickClip.Tests`
- `class NativeSettingsPresentationTests`

**tests\QuickClip.Tests\NativeSettingsPresentationTests.V22Assets.cs**
- `namespace QuickClip.Tests`
- `class NativeSettingsPresentationTests`

**tests\QuickClip.Tests\NativeSettingsPresentationTests.V22P8.cs**
- `namespace QuickClip.Tests`
- `class NativeSettingsPresentationTests`

**tests\QuickClip.Tests\NativeSettingsPresentationTests.cs**
- `namespace QuickClip.Tests`
- `class NativeSettingsPresentationTests`

**tests\QuickClip.Tests\NativeSettingsRecordingBindingsTests.cs**
- `namespace QuickClip.Tests`
- `class NativeSettingsPresentationTests`

**tests\QuickClip.Tests\NativeSettingsServiceBindingsTests.cs**
- `namespace QuickClip.Tests`
- `class NativeSettingsServiceBindingsTests`
- `class NativeSettingsPresentationTests`

**tests\QuickClip.Tests\NativeSettingsThemeWorkflowTests.cs**
- `namespace QuickClip.Tests`
- `class NativeSettingsPresentationTests`

**tests\QuickClip.Tests\NativeSetupCompletionPresentationTests.cs**
- `namespace QuickClip.Tests`
- `class NativeSetupCompletionPresentationTests`

**tests\QuickClip.Tests\NativeSharedRangeTests.cs**
- `namespace QuickClip.Tests`
- `class NativeSharedRangeTests`
- `struct Frame`

**tests\QuickClip.Tests\NativeShellActivityTests.cs**
- `namespace QuickClip.Tests`
- `class NativeShellActivityTests`

**tests\QuickClip.Tests\NativeShellChromeTests.cs**
- `namespace QuickClip.Tests`
- `class NativeShellChromeTests`

**tests\QuickClip.Tests\NativeShellStorageTests.cs**
- `namespace QuickClip.Tests`
- `class NativeShellStorageTests`
- `class Scratch`

**tests\QuickClip.Tests\NativeSoundWaveLifetimeTests.cs**
- `namespace QuickClip.Tests`
- `class NativeSoundWaveLifetimeTests`

**tests\QuickClip.Tests\NativeStorageAccountingTests.cs**
- `namespace QuickClip.Tests`
- `class NativeStorageAccountingTests`

**tests\QuickClip.Tests\NativeThemeAuthoringTests.cs**
- `namespace QuickClip.Tests`
- `class NativeSettingsPresentationTests`

**tests\QuickClip.Tests\NativeThemeCardTests.cs**
- `namespace QuickClip.Tests`
- `class NativeSettingsPresentationTests`

**tests\QuickClip.Tests\NativeThemePreferencesTests.cs**
- `namespace QuickClip.Tests`
- `class NativeThemePreferencesTests`

**tests\QuickClip.Tests\NativeTrashBatchMediaTests.cs**
- `namespace QuickClip.Tests`
- `class NativeTrashBatchMediaTests`

**tests\QuickClip.Tests\NativeTrashJournalTests.cs**
- `namespace QuickClip.Tests`
- `class NativeTrashJournalTests`

**tests\QuickClip.Tests\NativeTrashPolicyAdmissionTests.cs**
- `namespace QuickClip.Tests`
- `class NativeTrashPolicyAdmissionTests`

**tests\QuickClip.Tests\NativeTrashWorkspaceTests.cs**
- `namespace QuickClip.Tests`
- `class NativeTrashWorkspaceTests`

**tests\QuickClip.Tests\NativeUtilityOverlayTests.cs**
- `namespace QuickClip.Tests`
- `class NativeUtilityOverlayTests`

**tests\QuickClip.Tests\NativeVii01ShellTests.cs**
- `namespace QuickClip.Tests`
- `class NativeVii01ShellTests`

**tests\QuickClip.Tests\ObsAcquisitionDiagnosticsTests.cs**
- `namespace QuickClip.Tests`
- `class ObsAcquisitionDiagnosticsTests`

**tests\QuickClip.Tests\ObsAutomaticAdmissionTests.cs**
- `namespace QuickClip.Tests`
- `class ObsAutomaticAdmissionTests`

**tests\QuickClip.Tests\ObsExactSelectorTests.cs**
- `namespace QuickClip.Tests`
- `class ObsExactSelectorTests`

**tests\QuickClip.Tests\ObsFallbackSafetyTests.cs**
- `namespace QuickClip.Tests`
- `class ObsFallbackSafetyTests`

**tests\QuickClip.Tests\ObsGameBridgeTests.cs**
- `namespace QuickClip.Tests`
- `class ObsGameBridgeTests`

**tests\QuickClip.Tests\ObsGameTargetTests.cs**
- `namespace QuickClip.Tests`
- `class ObsGameTargetTests`
- `class FakeProbe`
- `class FakeWatch`
- `class FakeWatcher`
- `class TimedInput`
- `class FakeCapture`

**tests\QuickClip.Tests\ObsHookEpochTests.cs**
- `namespace QuickClip.Tests`
- `class ObsHookEpochTests`

**tests\QuickClip.Tests\ObsHostProcessTests.cs**
- `namespace QuickClip.Tests`
- `class ObsHostProcessTests`

**tests\QuickClip.Tests\ObsMemoryDiagnosticsTests.cs**
- `namespace QuickClip.Tests`
- `class ObsMemoryDiagnosticsCollection`
- `class ObsMemoryDiagnosticsTests`
- `class FakeHost`

**tests\QuickClip.Tests\ObsModuleLocalUpdaterTests.cs**
- `namespace QuickClip.Tests`
- `class ObsModuleLocalUpdaterCollection`
- `class ObsModuleLocalUpdaterTests`

**tests\QuickClip.Tests\ObsNtBrokerLeaseTests.cs**
- `namespace QuickClip.Tests`
- `class ObsNtBrokerLeaseTests`
- `class ChildFixture`

**tests\QuickClip.Tests\ObsNtTransportTests.cs**
- `namespace QuickClip.Tests`
- `class ObsNtTransportTests`
- `class MessageWindow`

**tests\QuickClip.Tests\ObsPrivateInitLayoutTests.cs**
- `namespace QuickClip.Tests`
- `class ObsPrivateInitLayoutTests`

**tests\QuickClip.Tests\ObsProducerPacingTests.cs**
- `namespace QuickClip.Tests`
- `class ObsProducerPacingTests`

**tests\QuickClip.Tests\ObsStockModuleGateTests.cs**
- `namespace QuickClip.Tests`
- `class ObsStockModuleGateTests`

**tests\QuickClip.Tests\OfflineReplayJourneyFinishTests.cs**
- `namespace QuickClip.Tests`
- `class OfflineReplayJourneyFinishTests`

**tests\QuickClip.Tests\OptInTests.cs**
- `namespace QuickClip.Tests`
- `class OptInFactAttribute`
- `class OptInTheoryAttribute`
- `class CaptureTheoryAttribute`

**tests\QuickClip.Tests\OwnedBundledObsBaselineTests.cs**
- `namespace QuickClip.Tests`
- `class OwnedBundledObsBaselineTests`

**tests\QuickClip.Tests\OwnedCapturePerformanceTests.cs**
- `namespace QuickClip.Tests`
- `class OwnedCapturePerformanceTests`
- `class GeneratedWindow`
- `namespace MuninnE2E`
- `class Check`

**tests\QuickClip.Tests\OwnedPortalObsMemoryTests.cs**
- `namespace QuickClip.Tests`
- `class OwnedPortalObsMemoryTests`

**tests\QuickClip.Tests\OwnedPortalObsProbeTests.cs**
- `namespace QuickClip.Tests`
- `class OwnedPortalObsProbeTests`

**tests\QuickClip.Tests\OwnedUtilityFixtureTests.cs**
- `namespace QuickClip.Tests`
- `class OwnedUtilityFixtureTests`

**tests\QuickClip.Tests\OwnedWgcReferenceMemoryTests.cs**
- `namespace QuickClip.Tests`
- `class OwnedWgcReferenceMemoryTests`

**tests\QuickClip.Tests\Pass4OwnerFeedbackTests.cs**
- `namespace QuickClip.Tests`
- `class Pass4OwnerFeedbackTests`

**tests\QuickClip.Tests\PassiveGameObservationTests.cs**
- `namespace QuickClip.Tests`
- `class PassiveGameObservationTests`

**tests\QuickClip.Tests\PersonalCaptureGuidanceTests.cs**
- `namespace QuickClip.Tests`
- `class PersonalCaptureGuidanceTests`

**tests\QuickClip.Tests\PersonalProfileMigrationTests.cs**
- `namespace QuickClip.Tests`
- `class PersonalProfileMigrationTests`
- `class Fixture`
- `class ManifestComparer`

**tests\QuickClip.Tests\PersonalUpdaterTests.cs**
- `namespace QuickClip.Tests`
- `class PersonalUpdaterTests`
- `class Fixture`
- `class ResponseHandler`
- `class Sink`

**tests\QuickClip.Tests\PhysicalFolderTagTests.cs**
- `namespace QuickClip.Tests`
- `class PhysicalFolderTagTests`

**tests\QuickClip.Tests\PostShareMediaStatusTests.cs**
- `namespace QuickClip.Tests`
- `class PostShareMediaStatusTests`

**tests\QuickClip.Tests\PreferredCaptureAttemptTests.cs**
- `namespace QuickClip.Tests`
- `class PreferredCaptureAttemptTests`
- `class Rig`

**tests\QuickClip.Tests\PreviewMixTests.cs**
- `namespace QuickClip.Tests`
- `class PreviewMixTests`
- `class Session`

**tests\QuickClip.Tests\ProfileTests.cs**
- `namespace QuickClip.Tests`
- `class ExclusiveProfileSettingsCollection`
- `class ProfileTests`

**tests\QuickClip.Tests\ProjectMemberRecoveryTests.cs**
- `namespace QuickClip.Tests`
- `class ProjectMemberRecoveryTests`
- `class Interrupted`

**tests\QuickClip.Tests\ProjectTests.cs**
- `namespace QuickClip.Tests`
- `class MontageTimelineTests`
- `class MontageExportTests`
- `class ProjectLibraryTests`

**tests\QuickClip.Tests\ProjectVerifiedLoadTests.cs**
- `namespace QuickClip.Tests`
- `class ProjectVerifiedLoadTests`

**tests\QuickClip.Tests\ProjectWorkspaceTests.cs**
- `namespace QuickClip.Tests`
- `class ProjectWorkspaceTests`

**tests\QuickClip.Tests\REC01PrimaryJourneyTests.cs**
- `namespace QuickClip.Tests`
- `class REC01PrimaryJourneyTests`

**tests\QuickClip.Tests\RecordedPublicationIngestionTests.cs**
- `namespace QuickClip.Tests`
- `class RecordedPublicationIngestionTests`

**tests\QuickClip.Tests\RecorderServiceSettingsTests.cs**
- `namespace QuickClip.Tests`
- `class RecorderServiceSettingsTests`

**tests\QuickClip.Tests\RecordingAudioMixTests.cs**
- `namespace QuickClip.Tests`
- `class RecordingAudioMixTests`

**tests\QuickClip.Tests\RecordingDefaultsTests.cs**
- `namespace QuickClip.Tests`
- `class RecordingDefaultsTests`

**tests\QuickClip.Tests\RecordingDimensionsTests.cs**
- `namespace QuickClip.Tests`
- `class RecordingDimensionsTests`

**tests\QuickClip.Tests\RecordingFeedbackReadinessTests.cs**
- `namespace QuickClip.Tests`
- `class RecordingFeedbackReadinessTests`

**tests\QuickClip.Tests\RecordingHotkeysTests.cs**
- `namespace QuickClip.Tests`
- `class RecordingHotkeysTests`

**tests\QuickClip.Tests\RecordingLifecycleTests.cs**
- `namespace QuickClip.Tests`
- `class RecordingLifecycleTests`
- `class Backend`
- `class RecoveryClock`

**tests\QuickClip.Tests\RecordingMetadataCompatibilityTests.cs**
- `namespace QuickClip.Tests`
- `class RecordingMetadataCompatibilityTests`
- `class Playback`

**tests\QuickClip.Tests\RecordingPreviewTests.cs**
- `namespace QuickClip.Tests`
- `class RecordingPreviewTests`

**tests\QuickClip.Tests\RecordingProfileSelectionTests.cs**
- `namespace QuickClip.Tests`
- `class RecordingProfileSelectionTests`

**tests\QuickClip.Tests\RecordingSettingsServiceTests.cs**
- `namespace QuickClip.Tests`
- `class RecordingSettingsServiceTests`

**tests\QuickClip.Tests\RecordingSettingsViewTests.cs**
- `namespace QuickClip.Tests`
- `class RecordingSettingsViewTests`

**tests\QuickClip.Tests\RecordingStatusIconTests.cs**
- `namespace QuickClip.Tests`
- `class RecordingStatusIconTests`

**tests\QuickClip.Tests\RecordingTests.cs**
- `namespace QuickClip.Tests`
- `class RecordingPresetTests`
- `class MicrophoneTests`
- `class GalleryLogicTests`
- `class Mp4InfoTests`

**tests\QuickClip.Tests\RecordingVideoOptionsTests.cs**
- `namespace QuickClip.Tests`
- `class RecordingVideoOptionsTests`

**tests\QuickClip.Tests\RecycleBinTests.cs**
- `namespace QuickClip.Tests`
- `class RecycleBinTests`

**tests\QuickClip.Tests\ReleaseNotesTests.cs**
- `namespace QuickClip.Tests`
- `class ReleaseNotesTests`

**tests\QuickClip.Tests\RemuxResultTests.cs**
- `namespace QuickClip.Tests`
- `class RemuxResultTests`

**tests\QuickClip.Tests\ReplacementRecoveryTests.cs**
- `namespace QuickClip.Tests`
- `class ReplacementRecoveryTests`

**tests\QuickClip.Tests\ReplayAutoConsolidationTests.cs**
- `namespace QuickClip.Tests`
- `class ReplayAdmissionOrderTests`
- `class FakeQueue`
- `class ReplayAutoConsolidationTests`
- `class Run`

**tests\QuickClip.Tests\ReplayDiskAdmissionTests.cs**
- `namespace QuickClip.Tests`
- `class ReplayDiskAdmissionTests`

**tests\QuickClip.Tests\ReplayOverlapMediaTests.cs**
- `namespace QuickClip.Tests`
- `class ReplayOverlapMediaTests`

**tests\QuickClip.Tests\ReplayOverlapSettingsTests.cs**
- `namespace QuickClip.Tests`
- `class ReplayOverlapSettingsTests`

**tests\QuickClip.Tests\ReplayOverlapTests.cs**
- `namespace QuickClip.Tests`
- `class ReplayOverlapTests`

**tests\QuickClip.Tests\ReplayPublicationTimingTests.cs**
- `namespace QuickClip.Tests`
- `class ReplayPublicationTimingTests`

**tests\QuickClip.Tests\ReplayRuntimeTests.cs**
- `namespace QuickClip.Tests`
- `class ReplayRuntimeTests`
- `struct TestFrame`

**tests\QuickClip.Tests\ReplaySegmentCatalogTests.cs**
- `namespace QuickClip.Tests`
- `class ReplaySegmentCatalogTests`
- `class Scratch`

**tests\QuickClip.Tests\ResizeContinuityOracleTests.cs**
- `namespace QuickClip.Tests`
- `class ResizeContinuityOracleTests`

**tests\QuickClip.Tests\SavedRecordingFoldersTests.cs**
- `namespace QuickClip.Tests`
- `class SavedRecordingFoldersTests`

**tests\QuickClip.Tests\SeekMarkerOverlayTests.cs**
- `namespace QuickClip.Tests`
- `class SeekMarkerOverlayTests`

**tests\QuickClip.Tests\SettingsExperienceTests.cs**
- `namespace QuickClip.Tests`
- `class SettingsExperienceTests`

**tests\QuickClip.Tests\SettingsMicrophoneCheckTests.cs**
- `namespace QuickClip.Tests`
- `class SettingsMicrophoneCheckTests`
- `class Fixture`

**tests\QuickClip.Tests\SettingsRailTests.cs**
- `namespace QuickClip.Tests`
- `class SettingsRailTests`

**tests\QuickClip.Tests\ShareRetentionTests.cs**
- `namespace QuickClip.Tests`
- `class ShareRetentionTests`

**tests\QuickClip.Tests\ShareRetryTests.cs**
- `namespace QuickClip.Tests`
- `class ShareRetryTests`
- `class FakeClipboard`

**tests\QuickClip.Tests\ShareTests.cs**
- `namespace QuickClip.Tests`
- `class SharePlanTests`
- `class ShareTests`
- `class Attempts`

**tests\QuickClip.Tests\SharedGameOwnershipTests.cs**
- `namespace QuickClip.Tests`
- `class SharedGameOwnershipTests`

**tests\QuickClip.Tests\SharedReplayCaptureAcceptanceTests.cs**
- `namespace QuickClip.Tests`
- `class SharedReplayCaptureAcceptanceTests`

**tests\QuickClip.Tests\SharedReplayExporterTests.cs**
- `namespace QuickClip.Tests`
- `class SharedReplayExporterTests`

**tests\QuickClip.Tests\SharedReplayManifestTests.cs**
- `namespace QuickClip.Tests`
- `class SharedReplayManifestTests`

**tests\QuickClip.Tests\SharedReplayPathRaceTests.cs**
- `namespace QuickClip.Tests`
- `class SharedReplayPathRaceTests`

**tests\QuickClip.Tests\SharedReplayPlaybackSafetyTests.cs**
- `namespace QuickClip.Tests`
- `class SharedReplayPlaybackSafetyTests`
- `struct NativeHook`
- `class SharedPlaybackFixture`

**tests\QuickClip.Tests\SharedReplayStoreTests.cs**
- `namespace QuickClip.Tests`
- `class SharedReplayStoreTests`

**tests\QuickClip.Tests\SharedTimelinePlannerTests.cs**
- `namespace QuickClip.Tests`
- `class SharedTimelinePlannerTests`

**tests\QuickClip.Tests\SharingProfilesTests.cs**
- `namespace QuickClip.Tests`
- `class SharingProfilesTests`

**tests\QuickClip.Tests\StableCaptureAdmissionTests.cs**
- `namespace QuickClip.Tests`
- `class StableCaptureAdmissionTests`

**tests\QuickClip.Tests\StandardReplayPublicationTests.cs**
- `namespace QuickClip.Tests`
- `class StandardReplayPublicationTests`

**tests\QuickClip.Tests\StartupTests.cs**
- `namespace QuickClip.Tests`
- `class StartupTests`

**tests\QuickClip.Tests\SteamManifestParserTests.cs**
- `namespace QuickClip.Tests`
- `class SteamManifestParserTests`

**tests\QuickClip.Tests\StorageDashboardTests.cs**
- `namespace QuickClip.Tests`
- `class StorageDashboardTests`
- `class FakeInventorySource`

**tests\QuickClip.Tests\StoreDiscoveryPreferencesTests.cs**
- `namespace QuickClip.Tests`
- `class StoreDiscoveryPreferencesTests`

**tests\QuickClip.Tests\TestSetup.cs**
- `namespace QuickClip.Tests`
- `class TestSetup`

**tests\QuickClip.Tests\ThemeTests.cs**
- `namespace QuickClip.Tests`
- `class ThemeTests`

**tests\QuickClip.Tests\ThumbnailFlightTests.cs**
- `namespace QuickClip.Tests`
- `class ThumbnailFlightTests`

**tests\QuickClip.Tests\TimelineViewportTests.cs**
- `namespace QuickClip.Tests`
- `class TimelineViewportTests`

**tests\QuickClip.Tests\TitleBarTests.cs**
- `namespace QuickClip.Tests`
- `class TitleBarTests`

**tests\QuickClip.Tests\UIADEditorLayoutTests.cs**
- `namespace QuickClip.Tests`
- `class UIADEditorLayoutTests`

**tests\QuickClip.Tests\UpdaterTests.cs**
- `namespace QuickClip.Tests`
- `class UpdaterTests`

**tests\QuickClip.Tests\UtilityRecordingPolicyTests.cs**
- `namespace QuickClip.Tests`
- `class UtilityRecordingPolicyTests`

**tests\QuickClip.Tests\V22DesktopContractTests.cs**
- `namespace QuickClip.Tests`
- `class V22DesktopContractTests`

**tests\QuickClip.Tests\V22GalleryReturnTests.cs**
- `namespace QuickClip.Tests`
- `class V22GalleryReturnTests`

**tests\QuickClip.Tests\V22MediaMetadataTests.cs**
- `namespace QuickClip.Tests`
- `class V22MediaMetadataTests`

**tests\QuickClip.Tests\V22RecorderAuditTests.cs**
- `namespace QuickClip.Tests`
- `class V22RecorderAuditTests`

**tests\QuickClip.Tests\V22TimelineContractTests.cs**
- `namespace QuickClip.Tests`
- `class V22TimelineContractTests`

**tests\QuickClip.Tests\VerifiedWaveformCacheTests.cs**
- `namespace QuickClip.Tests`
- `class VerifiedWaveformCacheTests`

**tests\QuickClip.Tests\VideoBenchmarkTests.cs**
- `namespace QuickClip.Tests`
- `class VideoBenchmarkTests`

**tests\QuickClip.Tests\VoiceClippingTests.cs**
- `namespace QuickClip.Tests`
- `class FakeVoiceMic`
- `class VoiceWait`
- `class VoiceClippingTests`
- `class Rig`
- `class VoiceTapNativeTests`

**tests\QuickClip.Tests\VoiceFixtureTests.cs**
- `namespace QuickClip.Tests`
- `class VoiceFixtureFactAttribute`
- `class VoiceFixtures`
- `class VoiceModelFixtureTests`
- `class VoiceTriggerFixtureTests`
- `class Rig`
- `class VoiceEvalFixtureTests`

**tests\QuickClip.Tests\VoiceModelPackagingTests.cs**
- `namespace QuickClip.Tests`
- `class VoiceBundledFactAttribute`
- `class VoiceModelPackagingTests`

**tests\QuickClip.Tests\VoicePreferencesTests.cs**
- `namespace QuickClip.Tests`
- `class VoicePreferencesTests`

**tests\QuickClip.Tests\VoiceTriggerTests.cs**
- `namespace QuickClip.Tests`
- `class VoiceTriggerTests`

**tests\QuickClip.Tests\VoiceUnitTests.cs**
- `namespace QuickClip.Tests`
- `class VoiceUnitTests`

**tests\QuickClip.Tests\Wave4SettingsTests.cs**
- `namespace QuickClip.Tests`
- `class Wave4SettingsTests`

**tests\QuickClip.Tests\WaveBContinuityFixture.cs**
- `namespace QuickClip.Tests`
- `class WaveBContinuityFixture`

**tests\QuickClip.Tests\WaveBContinuityFixtureTests.cs**
- `namespace QuickClip.Tests`
- `class WaveBContinuityFixtureTests`

**tests\QuickClip.Tests\WaveformBinsTests.cs**
- `namespace QuickClip.Tests`
- `class WaveformBinsTests`

**tests\QuickClip.Tests\WaveformLaneTests.cs**
- `namespace QuickClip.Tests`
- `class WaveformLaneTests`

**tests\QuickClip.Tests\WaveformProcessLifetimeTests.cs**
- `namespace QuickClip.Tests`
- `class WaveformProcessLifetimeTests`

**tests\QuickClip.Tests\WebBridgeTests.cs**
- `namespace QuickClip.Tests`
- `class WebBridgeTests`
- `class Sink`
- `class FakeWindow`
- `class WebPlaybackTests`
- `class Probe`
- `class FakeEngine`
- `class FakeGeometry`
- `class Harness`
- `class NullWindow`
- `class Sink`

**tests\QuickClip.Tests\WebEditorExportTests.cs**
- `namespace QuickClip.Tests`
- `class WebEditorExportTests`
- `class WaveformSink`
- `class NoWindow`
- `class FinishSoundGeometry`

**tests\QuickClip.Tests\WebLibraryAnnotationsTests.cs**
- `namespace QuickClip.Tests`
- `class WebLibraryAnnotationsTests`

**tests\QuickClip.Tests\WebLibraryImportTests.cs**
- `namespace QuickClip.Tests`
- `class WebLibraryImportTests`
- `class WebLibraryImportMediaTests`

**tests\QuickClip.Tests\WebNativePlaybackMediaTests.cs**
- `namespace QuickClip.Tests`
- `class WebNativePlaybackMediaTests`

**tests\QuickClip.Tests\WebSettingsServiceTests.cs**
- `namespace QuickClip.Tests`
- `class WebSettingsServiceTests`

**tests\QuickClip.Tests\WebThumbnailTests.cs**
- `namespace QuickClip.Tests`
- `class WebThumbnailTests`

**tests\QuickClip.Tests\WebmOverlayAnimationTests.cs**
- `namespace QuickClip.Tests`
- `class WebmOverlayAnimationTests`

**tests\QuickClip.Tests\X7EditorSoundStagingTests.cs**
- `namespace QuickClip.Tests`
- `class X7EditorSoundStagingTests`
- `class NoSurface`

**tests\QuickClip.Tests\XGeneratedHardwareBenchmarkTests.cs**
- `namespace QuickClip.Tests`
- `class XGeneratedHardwareBenchmarkTests`

**tests\QuickClip.Tests\XiGalleryIdentityArtworkTests.cs**
- `namespace QuickClip.Tests`
- `class XiGalleryIdentityArtworkTests`

**tests\QuickClip.Tests\XiGodotMatrixTests.cs**
- `namespace QuickClip.Tests`
- `class XiGodotMatrixTests`

**tests\QuickClip.Tests\XiGodotNativeTimingTests.cs**
- `namespace QuickClip.Tests`
- `class XiGodotNativeTimingTests`

**tests\QuickClip.Tests\XiHookStockReference.cs**
- `namespace QuickClip.Tests`
- `class XiHookStockReference`

**tests\QuickClip.Tests\XiLiveAvSyncTests.cs**
- `namespace QuickClip.Tests`
- `class XiLiveAvSyncTests`

**tests\QuickClip.Tests\XiObsHookFocusTests.cs**
- `namespace QuickClip.Tests`
- `class XiObsHookFocusTests`

**tests\QuickClip.Tests\XiStockObsReference.cs**
- `namespace QuickClip.Tests`
- `class XiStockObsReference`

**tools\native-e2e\AcceptanceScenarios.cs**
- `namespace MuninnE2E`
- `class AcceptanceScenarios`

**tools\native-e2e\C18ServiceRunner.cs**
- `namespace MuninnE2E`
- `class C18ServiceRunner`

**tools\native-e2e\CandidatePin.cs**
- `namespace MuninnE2E`

**tools\native-e2e\CapturedClipProbe.cs**
- `namespace MuninnE2E`
- `class CapturedClipProbe`

**tools\native-e2e\ConcurrentProbe.cs**
- `namespace MuninnE2E`
- `class ConcurrentProbe`

**tools\native-e2e\EditorV3Probe.cs**
- `namespace MuninnE2E`
- `class EditorV3Probe`

**tools\native-e2e\Framework.cs**
- `namespace MuninnE2E`
- `class Check`
- `class NativePage`
- `class Core10`
- `class Suite`

**tools\native-e2e\LibraryHandsOnProbe.cs**
- `namespace MuninnE2E`
- `class LibraryHandsOnProbe`

**tools\native-e2e\OwnedGpuTrace.cs**
- `namespace MuninnE2E`
- `class OwnedGpuTrace`

**tools\native-e2e\OwnedWindowCaptureAdapter.cs**
- `namespace MuninnE2E`
- `class OwnedWindowCaptureAdapterBroker`
- `class OwnedWindowCaptureAdapter`

**tools\native-e2e\OwnedWindowCaptureAdapter.md**
- `# Owned video-only window fixture`

**tools\native-e2e\OwnedWindowCaptureAdapterLifetime.cs**
- `namespace MuninnE2E`
- `class OwnedWindowCaptureAdapterLifetime`

**tools\native-e2e\OwnedWindowCaptureAdapterTests.cs**
- `namespace MuninnE2E`
- `class OwnedWindowCaptureAdapterTests`
- `class ManualClock`
- `class RejectedBroker`

**tools\native-e2e\PerformanceProbe.cs**
- `namespace MuninnE2E`
- `class PerformanceProbe`

**tools\native-e2e\ProcessTrace.cs**
- `namespace MuninnE2E`
- `class ProcessTrace`

**tools\native-e2e\Program.cs**
- `class Program`

**tools\native-e2e\QuietBenchmark.cs**
- `namespace MuninnE2E`
- `class QuietBenchmark`
- `class Session`
- `struct UnicodeString`

**tools\native-e2e\README-ACCEPTANCE.md**
- `# Permanent native application acceptance`

**tools\native-e2e\README-RELEASE-PACKAGE-AUDIT.md**
- `# QA04: offline Personal release evidence consistency gate`

**tools\native-e2e\RequirementProbes.cs**
- `namespace MuninnE2E`
- `class RequirementProbes`

**tools\native-e2e\RuntimeAdmission.cs**
- `namespace MuninnE2E`
- `class RuntimeAdmission`
- `struct ProcessBasicInformation`

**tools\native-e2e\SemanticAgentPlan.cs**
- `namespace MuninnE2E`
- `class SemanticAgentPlan`

**tools\native-e2e\SettingsAcceptance.cs**
- `namespace MuninnE2E`
- `class SettingsAcceptance`

**tools\native-e2e\SyntheticCaptureFixture.cs**
- `namespace MuninnE2E`
- `class SyntheticCaptureFixture`
- `class OwnerPatternElement`

**tools\native-e2e\acceptance_registry.json**
- `"schema": 1`
- `"features": [`
- `"ownerFamilies": {`
- `"scenariosWithoutFeature": {`
- `"ownerLinkGaps": {}`
- `"openMismatches": {`
- `"handsOnRegistry": "hands_on_registry.json"`
- `"noninteractiveExceptions": {`

**tools\native-e2e\audit_skips.py**
- `GATES={ "QUICKCLIP_TEST_CAPTURE":("capture-hardware",["R-01","S-03"],"Explicit isolated capture lease, synthetic source, hardware and decoded output."), "QUICKCLIP_TEST_PROCESS_LOOPBACK":("capture-hardware",["R-01","S-04"],"Isolated generated process audio, compatible OS and explicit capture lease."), "QUICKCLIP_TEST_OBS_GAME_BRIDGE":("capture-hardware",["R-01"],"Isolated synthetic game texture, capture lease, pinned OBS runtime."), "QUICKCLIP_TEST_OBS_HOST":("obs-host",["R-01","R-02"],"Review exact child host and pinned OBS runtime; private isolated process test, no desktop capture."), "QUICKCLIP_TEST_OWNED_WINDOW":("capture-hardware",["R-01"],"Explicit capture lease, exact generated HWND and fresh contained output; native diagnostic, not the automatic game route."), "QUICKCLIP_TEST_OWNED_DESKTOP":("capture-hardware",["R-01","R-03"],"Explicit capture lease, authorized stationary display, generated window and tone children; gapless replay and stalled-display retirement."), "MUNINN_TEST_LIVE_AV_SYNC":("capture-hardware",["R-01","S-04"],"Idle physical display, Personal non-default data root and generated A/V and tone processes; decoded stems compared with fixture logs."), "MUNINN_TEST_GENERATED_HARDWARE":("capture-performance",["R-01","R-03"],"Exact owned synthetic window and pinned benchmark lab; hardware route calibration, no display capture."), "MUNINN_TEST_GODOT_MATRIX":("capture-performance",["R-01","R-03"],"Pinned independent Godot fixture window and native timing; no display capture, physical input or audio endpoint."), "MUNINN_TEST_GODOT_NATIVE_TIMING":("capture-performance",["R-01","R-03"],"Pinned independent Godot fixture window and native timing; no display capture, physical input or audio endpoint."), "MUNINN_TEST_OBS_HOOK_FOCUS":("capture-hardware",["R-01","R-02"],"Exact owned independent game fixture, pinned OBS hook and settled title identity; idle unlocked desktop."), "MUNINN_TEST_OBS_OFFSETS_HELPER":("obs-host",["R-01","R-02"],"Bundled OBS offsets helper in this session: hidden 2x2 window and throwaway D3D9/D3D10 devices; no game, hook, file or setting."), "QUICKCLIP_TEST_OWNED_CAPTURE_PERF":("capture-performance",["R-01","R-03"],"Exclusive runtime lease, pinned native DLL, HEVC NVENC and quiet host; generated HWND only, not whole-application performance."), "QUICKCLIP_TEST_OBS_LAYOUT":("obs-host",["R-01","R-02"],"Pinned OBS runtime in a private child host; source-free mkdir layout diagnostic, no module, target or capture."), "QUICKCLIP_TEST_OBS_MODULE_LOCAL_INIT":("obs-host",["R-01","R-02"],"Exact pinned host/runtime, isolated graphical fixture and module-local initialization; no capture target."), "QUICKCLIP_TEST_BUNDLED_OBS_BASELINE":("capture-hardware",["R-01","R-03"],"Exclusive admission and runtime lease, pinned generated D3D11 window and authorized display; decoded recording required."), "QUICKCLIP_TEST_OWNER_PORTAL_OBS":("capture-hardware",["R-01"],"Exclusive admission and runtime lease, exact owned window, pinned OBS host and actual recording probe."), "QUICKCLIP_TEST_OWNER_PORTAL_MEMORY":("capture-performance",["R-01","R-03","R-05"],"Exclusive admission and runtime lease, generated portal window, controlled OBS preview/recording cycles and resource measurements."), "QUICKCLIP_TEST_WGC_REFERENCE_MEMORY":("capture-performance",["R-01","R-03","R-05"],"Exclusive admission and runtime lease, generated WGC source, replay and memory recovery under controlled workload."), "QUICKCLIP_TEST_RECYCLE_BIN":("recycle-bin",["C-13","C-14"],"Explicit disposition and authorized Windows Recycle Bin fixture operation; no owner data."), "QUICKCLIP_TEST_DISCOVERY_SYMLINK":("reparse",["GM-10","R-04","G0-06"],"Contained disposable link target and existing Windows link privilege; no privilege/system change."), "QUICKCLIP_TEST_NOTIFICATION_WINDOW":("window",["S-08"],"Explicit isolated window/visual lease; verify fixture notification only."), "QUICKCLIP_TEST_FRONTEND_WINDOWS":("window",["R-02","S-07","S-08","A-02"],"Explicit isolated window/physical lease; verify original UI workflow applicability."), "QUICKCLIP_TEST_SHARING_WINDOWS":("window",["E-15","S-09"],"Explicit isolated window/physical lease and disposable profile."), "QUICKCLIP_TEST_DIAGNOSTIC_BENCHMARK":("diagnostics-benchmark",["R-03","R-02"],"Isolated profile and controlled host load; synthetic producer only, not application performance."), "VoiceFixtureFact":("voice-fixtures",["R-02","S-08"],"Pinned ONNX models and synthetic WAV fixtures; eval data for VoiceEvalFixtureTests; no private microphone."), "VoiceBundledFact":("voice-packaging",["R-04","R-02"],"Build with pinned bundled models and license texts; packaging qualification, no microphone."), }`
- `CONDITIONAL_PASSES={ "AppVolumeTests.Cached_notification_survives_temporary_STA_and_subscriber_failure":"STA initialization is asserted, but without a render session the mixer notification assertions do not run.", "AppVolumeTests.Level_and_mute_reach_the_mixer_and_mixer_changes_are_reported":"No render endpoint/session: no mixer assertion runs.", "AppVolumeTests.Apps_with_audio_are_listed":"No render endpoint/session: no assertion runs.", "AppVolumeTests.Preview_audio_is_listed_as_QuickClip_in_the_mixer":"No render endpoint/session: no assertion runs.", "CaptureEngineTests.Display_dimensions_use_physical_source_modes_and_report_all_apis":"No native capture DLL: live display assertions do not run.", "ClipFeedbackTests.Opt_in_chime_plays_on_an_active_render_endpoint":"QUICKCLIP_TEST_CHIME_OUTPUT unset: plays nothing, should be an explicit opt-in skip.", "CustomNotificationSoundTests.Bundled_pcm_can_be_decoded_as_custom_audio_without_writing_a_conversion_file":"No FFmpeg: no decode runs.", "NativeSharedRangeTests.Native_range_includes_previous_IDR_and_all_four_audio_video_stems":"No native capture DLL: no assertion runs.", "NativeSharedRangeTests.Native_range_respects_exclusive_after_end_bound_and_source_clear":"No native capture DLL: no assertion runs.", "NativeSharedRangeTests.Native_empty_or_inverted_range_cannot_become_a_source":"No native capture DLL: no assertion runs.", "SharedReplayExporterTests.Real_FFmpeg_two_resolution_two_audio_source_export_decodes_and_keeps_stems":"No FFmpeg: no export or decode runs.", "VoiceTapNativeTests.Without_a_recording_there_is_no_tap_to_open":"No native capture DLL: no assertion runs.", "WebmOverlayAnimationTests.Bundled_ffmpeg_decodes_a_real_alpha_webm_without_losing_transparency":"No FFmpeg/FFprobe: no decode runs.", }`
- `SKIP=re.compile(r"^\s{2}Skipped QuickClip\.Tests\.(\w+)\.(\w+)(?:\([^\r\n]*\))?\s+\[.*\]\s*$",re.M)`
- `GATE=re.compile(r'^\s*\[(?:(?:OptInFact|OptInTheory)\("([A-Z0-9_]+)"|(CaptureTheory|VoiceFixtureFact|VoiceBundledFact)\b|((?:Fact|Theory)\(.*\bSkip\s*=))')`
- `CLASS=re.compile(r"^\s*(?:(?:public|internal|private|file|sealed|static|abstract|partial)\s+)*class\s+(\w+)")`
- `METHOD=re.compile(r"\bpublic\s+[^=;(]*?\b(\w+)\s*\(")`
- `GUARD=re.compile(r"^\s*if\s*\((.*)\)\s*return;")`
- `PREREQUISITE=re.compile(r"GetEnvironmentVariable|\.IsAvailable\b|\bDeps\.FF|\bAppVolume\.|\b(?:ffmpeg|encoder|monitor)\s*==\s*null")`
- `TEST=re.compile(r"^\s*\[(?:Fact|Theory|OptInFact|OptInTheory|CaptureTheory|VoiceFixtureFact|VoiceBundledFact)\b")`
- `def indent(line)`
- `def owner_class(lines,i)`
- `def gated(sources)`
- `def conditional_passes(sources)`
- `def classify(raw,sources)`
- `def audit(checkout,log,head)`
- `def main()`

**tools\native-e2e\c18-harness\Program.cs**
- `class Program`

**tools\native-e2e\c18-harness\ServiceCases.cs**
- `class Program`

**tools\native-e2e\candidate-default.json**
- `"schema": 1`
- `"package": "7. Evidence/qa-e2e-20261129/qa-containment-0d3a135"`
- `"head": "0d3a1354742b7b78e16f99428c3e3cf850c00f51"`
- `"manifestSha256": "BFC976DD2604E1E2069814FB8314A2435DAB9E291CA98F415A4BF15914818A84"`
- `"launcherSha256": "B658DC57758894B9E3E956B19B42155405D159498A89E66C3EC776DDAE99D93A"`

**tools\native-e2e\candidate_pin.py**
- `HERE=Path(__file__).resolve().parent`
- `ROOT=next(p for p in HERE.parents if (p/"WORKSPACE.md").is_file())`
- `EVIDENCE=ROOT/"7. Evidence"`
- `DEFAULT=HERE/"candidate-default.json"`
- `ENV="MUNINN_QA_PIN"`
- `def sha(p)`
- `def contained(path, parent, must_exist=True)`
- `def active_checkout(path)`
- `def load(pin_path=None)`

**tools\native-e2e\hands_on_registry.json**
- `"schema": 1`
- `"scope": "H5 supplemental gates, not new owner checklist IDs; historic evidence not current candidate pass"`
- `"requirements": [`

**tools\native-e2e\inspect_capture_trace.py**
- `CONFIG = dict(cycles=3, liveSeconds=30, recoverySeconds=10, encoder="hevc_nvenc", backend="GameWindowGraphics", width=320, height=240, fps=30, videoKbps=2000, bufferSeconds=8, audio=False, cursor=False)`
- `def audit(rows)`
- `def load(path)`

**tools\native-e2e\motion_media_oracle.py**
- `def number(v)`
- `def valid_sha(v)`
- `def probe(fp,path,frames=False)`
- `def geometry(doc)`
- `def source_pts(fp,source)`
- `def validate_frame_records(case,source_sha,pts,duration)`
- `def decode_frame(ff,path,index=0,crop=None,scaled=False)`
- `def mae(a,b)`
- `def verify_frame_files(ff,fp,source,folder,case,source_sha,pts,duration,seen_names,seen_hashes)`
- `def decoder_crop(record,source_size)`
- `def retained_output(profile,media,records,source_sha)`
- `def verify_retained_media(ff,fp,source,edited,crop,source_size,expected_duration=2.0)`

**tools\native-e2e\owner_coverage.py**
- `HERE=Path(__file__).resolve().parent`
- `ROOT=next(p for p in HERE.parents if (p/"WORKSPACE.md").is_file())`
- `CHECKLIST=ROOT/"6. Research/Native-Frontend-20261128/PhaseIV/OWNER-CORE38-ACCEPTANCE-CHECKLIST-20261129.md"`
- `LINKS=json.loads("{\"G0-01\":\"shell.lifecycle visual.motion\",\"G0-02\":\"shell.lifecycle visual.motion\",\"G0-03\":\"shell.jobs-keys visual.motion\",\"G0-04\":\"editor.transport-detail shell.lifecycle visual.motion\",\"G0-05\":\"gallery.search shell.lifecycle\",\"G0-06\":\"gallery.cards release.migration\",\"G0-07\":\"shell.lifecycle recovery.conflicts visual.motion\",\"C-01\":\"gallery.cards settings.storage\",\"C-02\":\"gallery.hover visual.motion\",\"C-03\":\"gallery.cards visual.motion\",\"C-04\":\"gallery.cards games.catalogue visual.motion\",\"C-05\":\"gallery.cards settings.appearance visual.motion\",\"C-06\":\"gallery.cards visual.motion performance.workloads\",\"C-07\":\"gallery.cards visual.motion\",\"C-08\":\"gallery.cards gallery.search visual.motion\",\"C-09\":\"gallery.cards visual.motion\",\"C-10\":\"gallery.cards gallery.hover visual.motion\",\"C-11\":\"gallery.search gallery.watcher recovery.overlap-montage visual.motion performance.workloads\",\"C-12\":\"recovery.trash-restore recovery.conflicts visual.motion\",\"C-13\":\"recovery.trash-restore recovery.conflicts settings.storage\",\"C-14\":\"recovery.conflicts settings.storage\",\"C-15\":\"gallery.cards settings.storage\",\"C-16\":\"gallery.cards\",\"C-17\":\"gallery.cards games.management release.migration\",\"C-18\":\"recovery.overlap-montage jobs.operations\",\"P-01\":\"editor.transport-detail editor.transport-export\",\"P-02\":\"editor.transport-detail editor.audio\",\"P-03\":\"editor.transport-detail visual.motion\",\"P-04\":\"editor.transport-detail visual.motion\",\"P-05\":\"editor.transport-detail visual.motion\",\"P-06\":\"editor.transport-detail visual.motion\",\"E-01\":\"editor.ranges\",\"E-02\":\"editor.ranges editor.transport-detail export.options-share\",\"E-03\":\"editor.ranges\",\"E-04\":\"editor.ranges\",\"E-05\":\"editor.ranges editor.transport-detail\",\"E-06\":\"editor.transport-detail\",\"E-07\":\"editor.ranges visual.motion\",\"E-08\":\"editor.audio editor.transport-export\",\"E-09\":\"editor.audio\",\"E-10\":\"editor.transport-detail settings.general\",\"E-11\":\"editor.transport-detail shell.lifecycle\",\"E-12\":\"editor.transport-detail visual.motion\",\"E-13\":\"export.options-share recovery.conflicts\",\"E-14\":\"export.options-share settings.general\",\"E-15\":\"export.options-share settings.sharing release.migration\",\"E-16\":\"editor.transport-detail\",\"Q-01\":\"editor.ranges\",\"Q-02\":\"editor.transport-detail editor.ranges\",\"Q-03\":\"editor.transport-detail\",\"Q-04\":\"editor.ranges editor.transport-detail export.options-share\",\"A-01\":\"editor.ranges editor.transport-detail export.options-share\",\"A-02\":\"editor.transport-detail gallery.cards\",\"A-03\":\"editor.transport-detail visual.motion\",\"A-04\":\"editor.transport-detail gallery.cards\",\"A-05\":\"editor.ranges export.options-share jobs.operations\",\"A-06\":\"editor.ranges export.options-share\",\"A-07\":\"editor.transport-detail visual.motion\",\"A-08\":\"editor.ranges export.options-share\",\"GM-01\":\"games.catalogue visual.motion\",\"GM-02\":\"games.catalogue visual.motion\",\"GM-03\":\"games.management recording.capture settings.audio\",\"GM-04\":\"games.stores visual.motion\",\"GM-05\":\"games.stores games.catalogue\",\"GM-06\":\"games.stores visual.motion\",\"GM-07\":\"games.management visual.motion\",\"GM-08\":\"games.management visual.motion\",\"GM-09\":\"games.management visual.motion performance.workloads\",\"GM-10\":\"games.management games.catalogue\",\"GM-11\":\"games.management recording.capture\",\"GM-12\":\"games.management recording.capture\",\"GM-13\":\"games.management recording.capture\",\"GM-14\":\"games.management recording.capture\",\"S-01\":\"settings.session-mutations settings.recording settings.quality settings.capture settings.audio settings.camera settings.hotkeys settings.notifications settings.storage settings.sharing settings.general settings.appearance settings.diagnostics\",\"S-02\":\"settings.audio recording.capture\",\"S-03\":\"settings.audio recording.capture\",\"S-04\":\"settings.audio recording.capture\",\"S-05\":\"settings.navigation-themes games.catalogue\",\"S-06\":\"settings.appearance gallery.cards\",\"S-07\":\"settings.appearance release.migration\",\"S-08\":\"settings.notifications recording.capture release.migration\",\"S-09\":\"settings.general settings.sharing settings.storage settings.appearance games.management release.migration\",\"R-01\":\"recording.capture recording.preview-isolation editor.transport-export\",\"R-02\":\"shell.lifecycle settings.hotkeys onboarding editor.external-player performance.workloads visual.motion\",\"R-03\":\"recording.preview-isolation performance.workloads\",\"R-04\":\"release.migration\",\"R-05\":\"visual.motion performance.workloads release.migration\"}")`
- `CURRENT_ADD_LIMIT=10`
- `H5_SOURCE=ROOT/"6. Research/ChatGPT-Project-20261129/Tasks/OWNER-WAVE5-HANDS-ON-20261129.md"`
- `HISTORICAL_ACCEPTED=frozenset(("G0-05","A-06"))`
- `def hands_on(registry,owner_rows,source_text)`
- `ROW=re.compile(r"^- \[([ xX])\] ([A-Z0-9]+-\d{2}) \[([^\]]+)\] (.+)$",re.M)`
- `def load(path)`
- `def requirements(text, links, registry)`
- `def main()`

**tools\native-e2e\package_candidate.py**
- `def main()`

**tools\native-e2e\package_containment.py**
- `HERE=Path(__file__).resolve().parent`
- `ROOT=next(p for p in HERE.parents if (p/"WORKSPACE.md").is_file())`
- `SOURCE=ROOT/"3. Branches/muninn-qa-containment"`
- `HEAD="0d3a1354742b7b78e16f99428c3e3cf850c00f51"`
- `OLD=ROOT/"6. Research/Native-Frontend-20261128/Evidence/native-core-preview-38"`
- `E=ROOT/"7. Evidence/qa-e2e-20261129"`
- `PKG=E/"qa-containment-0d3a135"`
- `LOG=ROOT/"7. Evidence/qa-containment-strict-20261129/strict-test.log"`
- `LAUNCHER=ROOT/"6. Research/ChatGPT-Project-20261129/Local-Only/Launch-NativeCore-38-Contained.ps1"`
- `def require(x,msg)`
- `def sha(p)`
- `def git(*args)`
- `def ordinary(p)`
- `def inventory(root)`
- `def main()`

**tools\native-e2e\package_overlay.py**
- `KIND="overlay-qualification"`
- `SNAPSHOT=ROOT/"5. Data/Snapshots/Retired-Root-Fixtures-20261129"`
- `SEEDS=(".quickclip-sources/shared-fixture.mkv","Practice Arena/Ultrawide sweep.mp4","Practice-2026-11-27.mp4", "Training Lab/Color calibration.mp4","Training Lab/Portrait framing.mp4","Vertical-2026-11-26.mp4","fixture-a.mp4","fixture-b.mp4")`
- `RELEASE="src/QuickClip/bin/Release/net10.0-windows"`
- `LAUNCHER=r"""param([switch]$VerifyOnly,[switch]$PrepareOnly,[switch]$Qualification) $ErrorActionPreference='Stop' if(!$VerifyOnly -and !$PrepareOnly){throw 'Use the owned QA runner.'} Set-StrictMode -Version 3 # Overlay qualification package; disposable fixtures only. Never a historical exact pin. $root=$PSScriptRoot $workspace=$root while($workspace -and !(Test-Path -LiteralPath (Join-Path $workspace 'WORKSPACE.md') -PathType Leaf)){$workspace=Split-Path -Parent $workspace} if(!$workspace){throw 'Muninn workspace not found'} function Assert-Ordinary([string]$path){for($p=$path;$p;$p=Split-Path -Parent $p){if((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Reparse path: $p"}}} # .NET hashing: script-module cmdlets such as Get-FileHash do not autoload when a PowerShell 7 parent leaks PSModulePath. function Get-Sha256([string]$path){$s=[Security.Cryptography.SHA256]::Create();$f=[IO.File]::OpenRead($path);try{[BitConverter]::ToString($s.ComputeHash($f)).Replace('-','')}finally{$f.Dispose();$s.Dispose()}} $manifestPath=Join-Path $root 'manifest.json' if((Get-Sha256 $manifestPath) -cne '__MANIFEST_SHA256__'){throw 'Manifest hash mismatch'} $manifest=[IO.File]::ReadAllText($manifestPath)|ConvertFrom-Json if($manifest.sourceKind -cne 'overlay-qualification'){throw 'Not an overlay qualification package'} $fixtures=Join-Path $root 'fixtures' Assert-Ordinary $fixtures if(@(Get-ChildItem -LiteralPath $fixtures -Recurse -Force|Where-Object{$_.Attributes -band [IO.FileAttributes]::ReparsePoint}).Count){throw 'Reparse point in fixtures'} if(@(Get-ChildItem -LiteralPath $fixtures -Recurse -File -Force).Count -ne @($manifest.fixtures).Count){throw 'Fixture count mismatch'} foreach($f in $manifest.fixtures){if((Get-Sha256 (Join-Path $fixtures ($f.path -replace '/','\'))) -cne $f.sha256){throw "Fixture hash mismatch: $($f.path)"}} if($VerifyOnly){'Verified overlay qualification package.';return} $fixtureRoot=Join-Path $workspace '5. Data\Fixtures' $mediaRoot=Join-Path $fixtureRoot 'Media' Assert-Ordinary $fixtureRoot;Assert-Ordinary $mediaRoot $name='native-core-preview-'+[guid]::NewGuid().ToString('N') $disposable=Join-Path $fixtureRoot $name $media=Join-Path $mediaRoot $name if((Test-Path -LiteralPath $disposable) -or (Test-Path -LiteralPath $media)){throw 'Disposable profile collision'} [IO.Directory]::CreateDirectory((Join-Path $disposable 'settings'))|Out-Null [IO.Directory]::CreateDirectory($media)|Out-Null [IO.File]::WriteAllText((Join-Path $disposable 'native-preview.marker'),'muninn-native-disposable-v1') [IO.File]::WriteAllText((Join-Path $disposable 'settings\settings.json'),'{"RecordingEnabled":false,"CheckForUpdates":false,"ClipsFolder":'+(ConvertTo-Json $media)+',"AdditionalClipSources":[]}') foreach($f in $manifest.fixtures){ $rel=$f.path -replace '/','\' $to=Join-Path $media $rel [IO.Directory]::CreateDirectory((Split-Path -Parent $to))|Out-Null [IO.File]::Copy((Join-Path $fixtures $rel),$to) if((Get-Sha256 $to) -cne $f.sha256){throw "Seed copy mismatch: $($f.path)"} } # Shared replay manifest bound to this profile's exact pool file identity, as the archived Core38 fixtures were. Add-Type -TypeDefinition @' using System;using System.IO;using System.Runtime.InteropServices;using Microsoft.Win32.SafeHandles; public static class MuninnOverlayFileId{ [StructLayout(LayoutKind.Sequential)] private struct Info{public ulong Volume;public ulong Low;public ulong High;} [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int c,out Info i,int s); public static string Read(string path){ using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){ Info i; if(!GetFileInformationByHandleEx(f.SafeFileHandle,18,out i,24)||(i.Low==0&&i.High==0))throw new IOException("No file identity"); return i.Volume.ToString("X16")+":"+i.Low.ToString("X16")+i.High.ToString("X16"); } } } '@ $pool=Join-Path $media '.quickclip-sources\shared-fixture.mkv' $file=Get-Item -LiteralPath $pool -Force $slice=[ordered]@{Source=[guid]::NewGuid().ToString();RelativePath='.quickclip-sources/shared-fixture.mkv';Identity=[MuninnOverlayFileId]::Read($pool); CreatedTicks=$file.CreationTimeUtc.Ticks;ModifiedTicks=$file.LastWriteTimeUtc.Ticks;Bytes=$file.Length; SourceFirstUs=0;SourceLastUs=3000000;FirstUs=0;LastUs=3000000;Width=640;Height=360} $replay=[ordered]@{Version=1;Id=[guid]::NewGuid().ToString();Session=[guid]::NewGuid().ToString();Epoch=1; CapturedAt=[DateTimeOffset]::UtcNow.ToString('o');Game='Synthetic shared replay';FirstUs=0;LastUs=3000000;IsCombined=$false;Slices=@($slice)} [IO.File]::WriteAllText((Join-Path $media 'Shared replay.qclip'),(ConvertTo-Json $replay -Depth 4)) "Disposable profile: $disposable" "Disposable media: $media" """`
- `def git(at,*args,binary=False)`
- `def source_state(work,head)`
- `def seed_rows()`
- `def main()`

**tools\native-e2e\packages.lock.json**
- `"version": 1`
- `"dependencies": {`

**tools\native-e2e\performance_report.py**
- `def load(p)`
- `def events(p)`
- `def stamp(x)`
- `def quiet_evidence(ev, samples, owned)`
- `def validate_resource_samples(samples, identities)`
- `def fixture_signature(entries)`
- `def summarize(run)`
- `def main()`

**tools\native-e2e\quiet-tests\Program.cs**
- `namespace MuninnE2E`
- `class Check`
- `class CandidatePin`
- `class Core10`

**tools\native-e2e\quiet-tests\README.md**
- `# Quiet benchmark protocol 2`

**tools\native-e2e\reconcile_acceptance.py**
- `def load(p)`
- `def semantic_receipts(lines,known)`
- `def source_ids(path,line)`
- `def reconcile(reg,run,source)`

**tools\native-e2e\release_package_audit.py**
- `ROOT = next(p for p in Path(__file__).absolute().parents if (p / "WORKSPACE.md").is_file())`
- `BLOCKERS = tuple(f"PUB-{i:02d}" for i in range(1, 10))`
- `POLICY = { "recipe": "8e1c712c79f75ee6bfb4f1303ce6bc5e21e667ed7d8b4ecb30bcf26789e255f6", "archives": { "ffmpeg": "33e50d43c978337588f143f1b8e88d332173827934d664eb960db30a7de8037c", "libmpv": "f07b97a72f2394a7798d6e1d36d952bbfd63577e25cef051f716751ea5dc9688", "innosetup": "f780898e402ff80612cc8d9fcb8c6e02932bd1cb4c900ffdaa31f9341cfb49f4", "obs": "18a68c325adbda6f6082d5281021a8d1e35a6432842800618e8690b71925c107", }, "obs": { "manifestSha256": "83e7555bf4a9852cf65fca832b8a5aa4f8d5b084358ff90a7cf6202e0cc01117", "sourceSha256": "784879e4ce0c5cc69a34bb6ae0ed7f0a7c5fad59950ba04c3b43614f1df41a0c", "licenseSha256": "8177f97513213526df2cf6184d8ff986c675afb514d4e68a404010521b880643", "runtimeCount": 114, }, }`
- `OBS_PREFIX = "obs-trial/"`
- `OBS_RUNTIME = OBS_PREFIX + "runtime/"`
- `OBS_HOST = OBS_PREFIX + "host/"`
- `OBS_MANIFEST = OBS_PREFIX + "obs-runtime-33.0.3.json"`
- `OBS_LICENSE = OBS_PREFIX + "OBS-33.0.3-COPYING.txt"`
- `OBS_NOTICE = OBS_PREFIX + "obs-bundled-runtime.md"`
- `OBS_HOST_APP = {OBS_HOST + "Muninn.ObsHost." + ext for ext in ("exe", "dll", "deps.json", "runtimeconfig.json")}`
- `OBS_HOST_RUNTIME = {OBS_HOST + name for name in ("coreclr.dll", "hostfxr.dll", "hostpolicy.dll", "System.Private.CoreLib.dll")}`
- `REQUIRED_COMPONENTS = { "muninn", "ffmpeg", "libmpv", "dotnet-runtime", "onnx-runtime", "webview2", "sqlite", "assets", "obs", }`
- `REQUIRED_FILES = { "Muninn.exe": "muninn", "Muninn.dll": "muninn", "QuickClipCapture.dll": "muninn", "libmpv-2.dll": "libmpv", "ffmpeg/ffmpeg.exe": "ffmpeg", "ffmpeg/ffprobe.exe": "ffmpeg", "LICENSE": "muninn", "THIRD-PARTY-NOTICES.md": "muninn", "quickclip-install-files.txt": "muninn", "coreclr.dll": "dotnet-runtime", "hostfxr.dll": "dotnet-runtime", "hostpolicy.dll": "dotnet-runtime", "Microsoft.Data.Sqlite.dll": "sqlite", "onnxruntime.dll": "onnx-runtime", "Microsoft.ML.OnnxRuntime.dll": "onnx-runtime", "onnxruntime_providers_shared.dll": "onnx-runtime", "Microsoft.Web.WebView2.Core.dll": "webview2", "Microsoft.Web.WebView2.Wpf.dll": "webview2", "SQLitePCLRaw.core.dll": "sqlite", "SQLitePCLRaw.provider.e_sqlite3.dll": "sqlite", "SQLitePCLRaw.batteries_v2.dll": "sqlite", "ffmpeg/avcodec-63.dll": "ffmpeg", "ffmpeg/avdevice-63.dll": "ffmpeg", "ffmpeg/avfilter-12.dll": "ffmpeg", "ffmpeg/avformat-63.dll": "ffmpeg", "ffmpeg/avutil-61.dll": "ffmpeg", "ffmpeg/swresample-7.dll": "ffmpeg", "ffmpeg/swscale-10.dll": "ffmpeg", "licenses/ONNX-Runtime-LICENSE.txt": "onnx-runtime", "licenses/ONNX-Runtime-ThirdPartyNotices.txt": "onnx-runtime", }`
- `NATIVE_SOURCE = {"ffmpeg", "libmpv", "muninn", "obs"}`
- `PINNED_VERSIONS = { "ffmpeg": "n9.0.2-48-gd4070a14ce", "libmpv": "a61f6c3abd", "onnx-runtime": "1.30.0", "webview2": "1.0.4314.35", "sqlite": "10.0.14", "obs": "33.0.3", }`
- `MAX_FILE = 4 * 1024**3`
- `MAX_TOTAL = 8 * 1024**3`
- `MAX_ENTRIES = 20000`
- `class AuditError(ValueError)`
- `def require(ok, code)`
- `def digest(p)`
- `def fields(v, keys, code)`
- `def hash_value(v)`
- `def safe_relative(v)`
- `def payload_path(v)`
- `def ordinary(p, directory=False)`
- `def contained_bundle(path)`
- `def file_ref(root, ref)`
- `def unique_json(p)`
- `def register_path(seen, path)`
- `def inventory(root)`
- `def manifest_inventory(rows)`
- `def verify_obs_delivery(payload, files, policy=POLICY)`
- `def verify_obs_archive(archive, pins)`
- `def payload_digest(files)`
- `def install_inventory(root, files)`
- `def zip_inventory(path, expected)`
- `def verify_notice_texts(payload, rows, files)`
- `def validate_components(rows, files, owners, evidence, policy, used_evidence)`
- `def validate(bundle, manifest_sha, policy=POLICY)`
- `def main(argv=None)`

**tools\native-e2e\reviewed_candidate.py**
- `BASELINE="64c408ae10a59172a536d8a59455b5c2707b616b"`
- `CANONICAL_CHECKPOINT="45b92be7129c8d78bef002cd411a1a3638e5bd7e"`
- `LIBRARY_CASES=frozenset(("gallery.badge-cohorts","gallery.metadata-restart"))`
- `MIN_APPLICABLE_PASSES=3340`
- `REVIEWED_SKIP_COUNT=65`
- `REVIEWED_SKIP_INVENTORY_SHA="520341BD5DC46CEF7D21E21ABFF4958BCD43D3F5BB3DAA42D98E0D7403F6AC43"`
- `def inventory_sha(rows)`
- `def require_regression(audit)`
- `def verify_regression_log(head, log, expected_sha)`
- `def verify_receipt(receipt)`
- `def verify_review(head, info, package, build_log)`

**tools\native-e2e\run_c18_services.py**
- `HERE=Path(__file__).resolve().parent`
- `SDK=pin.ROOT/"4. Shared/SDK"`
- `DONOR=pin.EVIDENCE/"library-games-20261129/wave8-source-pin.json"`
- `DONOR_SHA="6613BAE49B0B9824DA5B9ED174C55C3497A3A0ACFF331BDD27B31FBE69B983EA"`
- `SOURCE_NAMES=("Program.cs","ServiceCases.cs","C18.csproj")`
- `def write(path,obj)`
- `def inventory(package,manifest)`
- `def launch(args,cwd,env,log,expected,timeout)`
- `def run(out)`

**tools\native-e2e\run_e2e.py**
- `HERE=pathlib.Path(__file__).resolve().parent`
- `EXE=HERE/"bin/Release/net10.0-windows/MuninnNativeE2E.exe"`
- `SDK=backend.ROOT/"4. Shared/SDK"`
- `def run(args, logfile, timeout)`
- `def main()`

**tools\native-e2e\stage_matched_fixture.py**
- `FIXTURES = ROOT / "5. Data/Fixtures"`
- `BASE = FIXTURES / "qa02-matched"`
- `SOURCE = FIXTURES / "Media/native-core-preview-2b09846535744f8c985be79692af9f22"`
- `MANIFEST = ROOT / "7. Evidence/v5-perf-worker/QA02-matched-admission/fixture-manifest.json"`
- `MANIFEST_SHA = "5D0BF459F21FF494E8CEF0AE0B4ED570C1CFD8D0E58CF855249BCDC3A9821EA1"`
- `EXPECTED = { "fixture-a.mp4", "fixture-b.mp4", "Practice Arena/Ultrawide sweep.mp4", "Practice-2026-11-27.mp4", "Training Lab/Color calibration.mp4", "Training Lab/Portrait framing.mp4", "Vertical-2026-11-26.mp4", } | {f"qa-perf/qa-perf-{i:03}.mp4" for i in range(128)}`
- `VARIANTS = ("native", "original")`
- `RECEIPT = "fixture-receipt.json"`
- `TOTAL = 62_332_880`
- `K = C.WinDLL("kernel32", use_last_error=True)`
- `NO_FOLLOW = 0x00200000 | 0x02000000`
- `INVALID = C.c_void_p(-1).value`
- `class Info(C.Structure)`
- `def require(ok, message)`
- `def win(ok)`
- `def open_handle(path, access, share, disposition=OPEN)`
- `def ticks(ft)`
- `def identity(i)`
- `def stamp(h, directory=False)`
- `def utc_ticks(value)`
- `def ft(t)`
- `def set_times(h, created, modified)`
- `class Guard`
- `@contextlib.contextmanager def file(guard, path, create=False)`
- `def check_entry(h, stream, entry, destination=False)`
- `def load_manifest(guard)`
- `def run_path(run_id)`
- `def expected_tree(entries)`
- `def exact_names(guard, directory, expected)`
- `def read_sources(stack, guard, entries)`
- `def copy_one(guard, path, entry, source)`
- `def inspect_pair(guard, run, entries, sources, ids, receipt_present)`
- `def stage(run_id)`
- `def validate(run_id)`
- `def main()`

**tools\native-e2e\test_acceptance_registry.py**
- `HERE=Path(__file__).resolve().parent`
- `TESTS=HERE.parents[1]/"tests/QuickClip.Tests"`
- `PARTS=HERE.parents[1]/"src/QuickClip/Media/EditorParts.cs"`
- `def read(path)`
- `def test_sources()`
- `def scenarios()`
- `def probe_cases()`
- `class Registry(unittest.TestCase)`
- `class Skips(unittest.TestCase)`
- `class Parser(unittest.TestCase)`
- `class SemanticReceipts(unittest.TestCase)`
- `class SourceInventory(unittest.TestCase)`

**tools\native-e2e\test_capture_trace_coverage.py**
- `def fixture()`
- `class Coverage(unittest.TestCase)`

**tools\native-e2e\test_hands_on_contracts.py**
- `def motion_fixture()`
- `class H5Registry(unittest.TestCase)`
- `class Motion(unittest.TestCase)`
- `class ReviewedPin(unittest.TestCase)`
- `class ActualRestartReceipt(unittest.TestCase)`

**tools\native-e2e\test_matched_fixture.py**
- `class MatchedFixtureTests(unittest.TestCase)`

**tools\native-e2e\test_overlay_package.py**
- `class OverlayPackage(unittest.TestCase)`

**tools\native-e2e\test_parallel_contracts.py**
- `def sample(case,n)`
- `class PairContract(unittest.TestCase)`

**tools\native-e2e\test_performance_resources.py**
- `class ResourceTraceContracts(unittest.TestCase)`
- `class FixtureSignatureContracts(unittest.TestCase)`

**tools\native-e2e\test_qa_contracts.py**
- `class Coverage(unittest.TestCase)`
- `class Pin(unittest.TestCase)`

**tools\native-e2e\test_quiet_benchmark.py**
- `class QuietEvidence(unittest.TestCase)`

**tools\native-e2e\test_recording_pattern.py**
- `class RecordingPatternContracts(unittest.TestCase)`
- `def track(title,tones,default=False,channels=2)`
- `def generated(root,calibration,candidate)`
- `def obs_generated(root,calibration,package,expected_head,manifest_sha,strict_receipt,strict_log)`

**tools\native-e2e\test_release_package_audit.py**
- `def put(root, path, content)`
- `def ref(root, path)`
- `def json_put(root, path, data)`
- `class Bundle`
- `class ObsDeliveryInventoryTests(unittest.TestCase)`
- `class ReleaseAuditTests(unittest.TestCase)`

**tools\native-e2e\test_reviewed_regression.py**
- `BASELINE_HEAD = "d89f1c917c29f2959185ef9a7fafc10370059480"`
- `BASELINE_LOG_SHA = "F556BAA5902513E787F5A57038D6AC57EBAE0BEE2C085A18F0682211A2856C84"`
- `BASELINE_DIR = pin.EVIDENCE / "x-fleet-integration-20261206"`
- `class ReviewedRegression(unittest.TestCase)`

**tools\native-e2e\test_update_preview_contract.py**
- `HASH="A"*64`
- `def event(kind, **data)`
- `def gate(phase)`
- `class UpdatePreviewReceiptTests(unittest.TestCase)`

**tools\native-e2e\test_wave9_c18_contracts.py**
- `class C18Contracts(unittest.TestCase)`

**tools\native-e2e\test_wave9_media_contracts.py**
- `SHA="A"*64`
- `def frame_case()`
- `PTS=[.1+.05*i for i in range(16)]`
- `class FrameRecords(unittest.TestCase)`
- `class GalleryHoverRecords(unittest.TestCase)`
- `class IdentityRouteRecords(unittest.TestCase)`
- `class SplitterRecords(unittest.TestCase)`
- `class FixturePersistenceRecords(unittest.TestCase)`
- `class ActualFixtureMedia(unittest.TestCase)`

**tools\native-e2e\verify_backend.py**
- `ROOT=candidate_pin.ROOT`
- `PROFILE_ROOT=ROOT/"5. Data/Fixtures"`
- `PACKAGE=None`
- `MANIFEST_SHA=None`
- `def select_core(version)`
- `def require(condition,message)`
- `def sha(path)`
- `def ordinary(path)`
- `def profile_paths(profile)`
- `def manifest()`
- `def verify_seeds(media,expected)`
- `def inspect_db(db,media,output=None)`
- `def main()`

**tools\native-e2e\verify_c18_services.py**
- `def item_path(item,case)`
- `def restart(case,restore,boundary)`
- `def db_rows(path,root)`
- `def stream_info(fp,path)`
- `def pcm(ff,path,ordinal)`
- `def framemd5(ff,path)`
- `def trash_v5(case,ff,fp)`
- `def montage(case,ff,fp)`
- `def overlap(case,ff,fp)`
- `def historical()`
- `def restart_child_receipts(case, out, row)`
- `def verify(run,restart_only=False)`

**tools\native-e2e\verify_concurrent.py**
- `def require(ok,msg)`
- `def read(p)`
- `def stamp(x)`
- `def unique(events,kind)`
- `def verify(run)`
- `def pair(a,b)`
- `def main()`

**tools\native-e2e\verify_editor_v3.py**
- `def require(ok,msg)`
- `def verify_editor(package,manifest,media,db,seeds,details)`

**tools\native-e2e\verify_library_h5.py**
- `def require(ok,msg)`
- `def load(p)`
- `def verify_owned_restart(events)`
- `def envelope(run,launches)`
- `def badge_rows(conn)`
- `def named(rows,name)`
- `def verify(run)`
- `def main()`

**tools\native-e2e\verify_offscreen_h5.py**
- `MODES=("Watch","Quick Edit","Advanced")`
- `def number(v)`
- `def rect(v)`
- `def diagnose_clock_bracket_failure(doc)`
- `def validate_motion(records)`
- `IDENTITY_ROUTE_BASE="9479eb4c544c82875b4998f44d9905d0e1f467ba"`
- `IDENTITY_ROUTE_CHECKS=( "Associate imported fixture with exact game identity", "Identity query returns exactly the associated fixture", "Actual Games-to-library navigation: ", "Exact game facet selected rather than text search", "Game discovery UI detached", "Full library restored after Games navigation", )`
- `def identity_route_required(head)`
- `def validate_identity_route(records)`
- `def validate_splitters(records)`
- `def validate_gallery_hover(records)`
- `def decode(ff,path,filters=None,at=None)`
- `def mae(a,b)`
- `def frame_path(folder,name)`
- `def region_values(region)`
- `def verify_fixture_persistence(records,db,media,expected,region)`
- `def verify(run)`
- `def main()`

**tools\native-e2e\verify_probes.py**
- `CASES={ "editor.v3-parts":("A-06","ordered-overlap-per-part-crop-and-export"), "shell.clips-search-scope":("G0-05","clips-only-search"), "recovery.trash-restore":("C-12","trash-workspace-inventory-cancel-restore"), "gallery.preset-geometry":("C-05","presets-stable-on-owned-window-resize"), "gallery.favorite-continuity":("C-08","favorite-in-place-filter-and-revisit"), "games.store-filter":("GM-05","store-filter-preserves-discovery-state"), "editor.gain-controls":("E-09","numeric-gain-roundtrip-mute-and-mode-continuity"), }`
- `def require(ok,msg)`
- `UPDATE_CASE="settings.session-mutations"`
- `UPDATE_IDS={"Checkforupdatesautomatically","CheckForUpdatesNow"}`
- `UPDATE_REASON="Protected preview: no update service access."`
- `UPDATE_SCOPE="UIA read-only; no update action requested; not service-call telemetry"`
- `def verify_update_preview(events, planned_ids, settings_hash, saved_preference)`
- `def verify(run)`
- `def main()`

**tools\native-e2e\verify_recording_pattern.py**
- `TONES=(440,880,1320)`
- `def need(ok,message)`
- `def patch(frame,x,y)`
- `def phase(frame)`
- `def bits(frame,position)`
- `def source_code(frame)`
- `def tone(samples,hz)`
- `def audio_window(samples,rate,expected)`
- `def calibration(root)`
- `def media_path(file,root)`
- `def probe_json(probe,args,file)`
- `def validate_spec(spec)`
- `def packet_timing(probe,file,index,duration)`
- `def verify_video_packets(packets, pts, fps)`
- `def placeholder_geometry(frame)`
- `def load_obs_transition(spec,root,duration)`
- `def obs_minimized(frame,transition)`
- `def phase_run(phases,expected_start,fps)`
- `def analyze_track(ff,probe,file,stream,track,index,duration)`
- `def verify_file(file,root,ff,probe,spec)`
- `def verify_overlap(first,second,expected_offset)`
- `def verify_trim(original,export,trim_start,trim_duration)`
- `def decode_retained_video(file, root, ff, probe, *, sha, codec, width, height, fps, count)`
- `def compare_crop_interval(original, derivative, *, start, x, y, width, height, alternatives=True)`
- `def verify_owned_window_journey(directory, candidate, strict_log, expected_head)`
- `def recording(a)`

**tools\native-e2e\verify_visible_video.py**
- `def check(condition, message)`
- `def source_frame(version)`
- `def match(img,frame)`
- `def main()`

**tools\recording-qualification\capture_session_contract.py**
- `MODES = {"desktop": "ManualDesktop", "auto-game": "GameTriggered", "explicit-game": "GameTriggered", "utility": "Utility", "discord": "Companion"}`
- `TONES = {440, 880, 1320}`
- `def require(ok, message)`
- `def digest(path)`
- `def contained(path, root)`
- `@dataclass(frozen=True) class Route`
- `@dataclass(frozen=True) class Plan`
- `@dataclass(frozen=True) class Ready`
- `@dataclass(frozen=True) class Receipt`
- `class Lease(Protocol)`
- `class Driver(Protocol)`
- `def verify_receipt(plan, route, ready, receipt)`
- `def supervise(plan: Plan, acquire: Callable[[Plan], ContextManager[Lease]], driver: Driver)`
- `@dataclass(frozen=True) class SourceIdentity`
- `def verify_source_identity(expected: SourceIdentity, observed: SourceIdentity, root: Path)`
- `def verify_publication_evidence(plan, route, ready, receipt, observation, db)`
- `def verify_replay_pair(first, second, first_media, second_media, overlap_oracle)`
- `def verify_save_events(route, ready, receipt, observation, events, expected_scope, decoded)`
- `def verify_route_audio(route,decoded,export_decoded,original_plan,export_plan)`
- `def verify_live_publication(plan,route,ready,receipt,observation,db,events,expected_scope,
                            decoded,export_decoded,trim_oracle)`
- `def recorded_index_snapshot(plan,db,expected_paths)`
- `def verify_recorded_restart(plan,receipt,observation,expected_paths,before,after,processes,db,pin)`
- `def verify_source_loss_save(plan, before_paths, before_index, after_index, events, *, lost_epoch, lost_source)`
- `@dataclass(frozen=True) class ObsTargetIdentity`
- `def verify_obs_target(expected, observed, root)`
- `def verify_obs_transition_evidence(expected, observations, root, denied_output, media_root)`
- `def verify_obs_published_media(plan,route,ready,receipt,observation,db,transition,decoded,export_decoded,
                               *,require_transition,trim_oracle)`
- `def verify_staged_obs_package(package, head, manifest_sha, strict_receipt, strict_log)`
- `def preflight(plan_path, candidate_path, strict_log, obs_manifest_sha=None, obs_receipt=None)`

**tools\recording-qualification\test_capture_session_contract.py**
- `class TestContract(unittest.TestCase)`

---

## AGENTS.md

**Language:** Markdown | **Size:** 5.0 KB | **Lines:** 21

**Declarations:**

---

## BUILD.md

**Language:** Markdown | **Size:** 977 B | **Lines:** 13

**Declarations:**

---

## CONTRIBUTING.md

**Language:** Markdown | **Size:** 752 B | **Lines:** 7

**Declarations:**

---

## INDEX.md

**Language:** Markdown | **Size:** 477.5 KB | **Lines:** 21892

**Declarations:**

---

## PRIVACY.md

**Language:** Markdown | **Size:** 681 B | **Lines:** 7

**Declarations:**

---

## PUBLICATION-REVIEW.md

**Language:** Markdown | **Size:** 1.1 KB | **Lines:** 8

**Declarations:**

---

## README.md

**Language:** Markdown | **Size:** 2.4 KB | **Lines:** 54

**Declarations:**

---

## SECURITY.md

**Language:** Markdown | **Size:** 504 B | **Lines:** 5

**Declarations:**

---

## THIRD-PARTY-NOTICES.md

**Language:** Markdown | **Size:** 3.3 KB | **Lines:** 38

**Declarations:**

---

## packaging\AppxManifest.xml

**Language:** XML | **Size:** 10.0 KB | **Lines:** 104

**Declarations:**

---

## scripts\obs-runtime-32.2.2.json

**Language:** JSON | **Size:** 21.5 KB | **Lines:** 608

**Declarations:**

---

## scripts\obs-runtime-33.0.3.json

**Language:** JSON | **Size:** 28.6 KB | **Lines:** 578

**Declarations:**

---

## src\Muninn.Web\index.html

**Language:** HTML | **Size:** 719 B | **Lines:** 17

**Imports:**
- `/src/main.tsx`

**Declarations:**

---

## src\Muninn.Web\package-lock.json

**Language:** JSON | **Size:** 45.9 KB | **Lines:** 1212

**Declarations:**

---

## src\Muninn.Web\package.json

**Language:** JSON | **Size:** 739 B | **Lines:** 21

**Imports:**
- `typescript`
- `@types/react`
- `vite`
- `@types/react-dom`
- `react`
- `react-dom`

**Declarations:**

---

## src\Muninn.Web\scripts\test.mjs

**Language:** JavaScript | **Size:** 264 B | **Lines:** 6

**Imports:**
- `import './tests/bridge.test.mjs'`
- `import './tests/store.test.mjs'`
- `import './tests/ui.test.mjs'`
- `import '../tests/playback.check.mjs'`
- `import './tests/editor.test.mjs'`

---

## src\Muninn.Web\scripts\tests\bridge.test.mjs

**Language:** JavaScript | **Size:** 6.5 KB | **Lines:** 154

**Imports:**
- `import assert from 'node:assert/strict'`
- `import { after, before, describe, test } from 'node:test'`
- `import { clip, createLoader, fakePort, page, recording, snapshot } from './support.mjs'`

---

## src\Muninn.Web\scripts\tests\editor.test.mjs

**Language:** JavaScript | **Size:** 6.5 KB | **Lines:** 118

**Imports:**
- `import assert from 'node:assert/strict'`
- `import { after, before, describe, test } from 'node:test'`
- `import { createElement } from 'react'`
- `import { renderToStaticMarkup } from 'react-dom/server'`
- `import { createLoader } from './support.mjs'`

---

## src\Muninn.Web\scripts\tests\store.test.mjs

**Language:** JavaScript | **Size:** 6.7 KB | **Lines:** 189

**Imports:**
- `import assert from 'node:assert/strict'`
- `import { after, before, describe, test } from 'node:test'`
- `import {
  autoRespond,
  clip,
  createLoader,
  fakePort,
  flush,
  page,
  recording,
  snapshot,
} from './support.mjs'`

---

## src\Muninn.Web\scripts\tests\support.mjs

**Language:** JavaScript | **Size:** 3.3 KB | **Lines:** 114

**Imports:**
- `import { fileURLToPath } from 'node:url'`
- `import { createServer } from 'vite'`

**Declarations:**

`const root = fileURLToPath(new URL('../../', import.meta.url))`

---

## src\Muninn.Web\scripts\tests\ui.test.mjs

**Language:** JavaScript | **Size:** 6.5 KB | **Lines:** 142

**Imports:**
- `import assert from 'node:assert/strict'`
- `import { after, before, describe, test } from 'node:test'`
- `import { createElement } from 'react'`
- `import { renderToStaticMarkup } from 'react-dom/server'`
- `import { clip, createLoader, settings, snapshot } from './support.mjs'`

---

## src\Muninn.Web\scripts\verify-waveform-wire.mjs

**Language:** JavaScript | **Size:** 1.9 KB | **Lines:** 33

**Imports:**
- `import assert from 'node:assert/strict'`
- `import { readFile } from 'node:fs/promises'`
- `import { createLoader, fakePort } from './tests/support.mjs'`

**Declarations:**

`const fixture=JSON.parse(await readFile(process.argv[2],'utf8'))`

`const fixed=JSON.parse(fixture.fixedWire)`

`const legacy=JSON.parse(fixture.legacyWire)`

`const loader=await createLoader()`

---

## src\Muninn.Web\src\App.tsx

**Language:** TypeScript | **Size:** 3.9 KB | **Lines:** 90

**Imports:**
- `import { useCallback, useEffect, useReducer, useRef, useState, useSyncExternalStore } from 'react'`
- `import { Shell } from './components/Shell'`
- `import { resolveShortcut, resolveTransportShortcut } from './lib/shortcuts'`
- `import { PLAYBACK_COMMAND_CAPABILITY } from './bridge/types'`
- `import type { AppStore } from './state/store'`
- `import { initialUi, uiReducer } from './state/ui'`
- `import type { UiPatch } from './state/ui'`

**Declarations:**

`function useViewportWidth(): number`

---

## src\Muninn.Web\src\bridge\client.ts

**Language:** TypeScript | **Size:** 8.2 KB | **Lines:** 236

**Imports:**
- `import { BridgeError } from './errors'`
- `import { ID_PATTERN, SchemaError, isRecord, parseEvent, parseParams, parseResponse, parseResult } from './schema'`
- `import { MAX_REQUEST_BYTES, PROTOCOL_VERSION } from './types'`
- `import type { BridgeEvent, Method, MethodMap } from './types'`

**Declarations:**

`interface Pending`
  - `method: Method`
  - `resolve: (value: unknown) => void`
  - `reject: (error: BridgeError) => void`
  - `cleanup: () => void`

`function randomPrefix(): string`

---

## src\Muninn.Web\src\bridge\errors.ts

**Language:** TypeScript | **Size:** 1.0 KB | **Lines:** 35

**Declarations:**

---

## src\Muninn.Web\src\bridge\schema.ts

**Language:** TypeScript | **Size:** 16.5 KB | **Lines:** 469

**Imports:**
- `import {
  MAX_PAGE_LIMIT,
  MAX_QUERY_LENGTH,
  OVERLAP_MODES,
  PLAYBACK_ACTIONS,
  PLAYBACK_STATUSES,
  RECORDING_MODES,
} from './types'`
- `import type {
  AppSnapshot,
  BridgeEvent,
  BridgeResponse,
  Clip,
  Game,
  LibraryPage,
  Method,
  MethodMap,
  PlaybackState,
  RecordingState,
  SettingsState,
} from './types'`

**Declarations:**

`type Check<T> = (value: unknown, path: string) => T`

`type Shape<T> =`

`const UTC_PATTERN = /^\d`

`const THUMBNAIL_HOST = 'muninn-media.invalid'`

`function object<T>(shape: Shape<T>): Check<T>`

`const text = (max: number, min = 0): Check<string> => (value, path) =>`

`const bool: Check<boolean> = (value, path) =>`

`const count: Check<number> = (value, path) =>`

`const nonNegative: Check<number> = (value, path) =>`

`const nullable = <T>(check: Check<T>): Check<T | null> => (value, path) => value === null ? null : check(value, path)`

`const list = <T>(check: Check<T>, max: number): Check<T[]> => (value, path) =>`

`const oneOf = <T extends string>(options: readonly T[]): Check<T> => (value, path) =>`

`const utc: Check<string> = (value, path) =>`

`const thumbnail: Check<string | null> = (value, path) =>`

`const recording = object<RecordingState>(`

`const settings = object<SettingsState>(`

`const game = object<Game>(`

`const snapshot = object<AppSnapshot>(`

`const clip = object<Clip>(`

`const libraryPage = object<LibraryPage>(`

`const empty = object<Record<string, never>>(`

`const volume: Check<number> = (value, path) =>`

`const playbackState = object<PlaybackState>(`

`const editSource = object<MethodMap['editor.inspect']['result']>(`

`const exportJob = object<MethodMap['editor.export']['result']>(`

`const editSelection = object<MethodMap['editor.export']['params']>(`

`const editDraft = object<MethodMap['editor.readDraft']['result']>(`

`const annotationFields =`

`const annotation=object<MethodMap['library.annotation']['result']>(annotationFields)`

`const results:`

`const noParams = object<Record<string, never>>(`

`const pageParams = object<MethodMap['library.page']['params']>(`

`const playbackIdParams = object<MethodMap['playback.open']['params']>(`

`const layoutShape = object<MethodMap['playback.layout']['params']>(`

`const layoutParams: Check<MethodMap['playback.layout']['params']> = (value, path) =>`

`const commandShape = object<MethodMap['playback.command']['params']>(`

`const commandParams: Check<MethodMap['playback.command']['params']> = (value, path) =>`

---

## src\Muninn.Web\src\bridge\types.ts

**Language:** TypeScript | **Size:** 8.4 KB | **Lines:** 237

**Declarations:**

---

## src\Muninn.Web\src\components\AnnotationPanel.tsx

**Language:** TypeScript | **Size:** 4.6 KB | **Lines:** 57

**Imports:**
- `import {useEffect,useState} from 'react'`
- `import type {Clip,ClipAnnotation} from '../bridge/types'`
- `import {toErrorInfo} from '../bridge/errors'`
- `import type {Commands} from './common'`

**Declarations:**

---

## src\Muninn.Web\src\components\CaptureMenu.tsx

**Language:** TypeScript | **Size:** 2.6 KB | **Lines:** 65

**Imports:**
- `import { OVERLAP_LABELS } from '../lib/format'`
- `import { captureStatus } from '../lib/presentation'`
- `import { UNAVAILABLE } from '../lib/unavailable'`
- `import type { AppState } from '../state/store'`
- `import { UnavailableButton } from './common'`
- `import type { Commands, UpdateUi } from './common'`

**Declarations:**

---

## src\Muninn.Web\src\components\ClipCard.tsx

**Language:** TypeScript | **Size:** 3.8 KB | **Lines:** 98

**Imports:**
- `import { useState } from 'react'`
- `import type { Clip } from '../bridge/types'`
- `import {toErrorInfo} from '../bridge/errors'`
- `import { formatDuration, formatSize, formatTime, initial, swatch } from '../lib/format'`
- `import { UNAVAILABLE } from '../lib/unavailable'`
- `import { Icon, Thumbnail, UnavailableButton } from './common'`

**Declarations:**

`interface ClipCardProps`
  - `clip: Clip`
  - `onOpen: (clip: Clip) => void`
  - `onEdit: (clip: Clip) => void`
  - `onFavorite?: (clip:Clip)=>Promise<void>`

---

## src\Muninn.Web\src\components\ClipView.tsx

**Language:** TypeScript | **Size:** 24.4 KB | **Lines:** 567

**Imports:**
- `import { useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore } from 'react'`
- `import { PLAYBACK_COMMAND_CAPABILITY } from '../bridge/types'`
- `import type { Clip, PlaybackAction } from '../bridge/types'`
- `import { formatDateTime, formatDuration, formatSize, formatTime } from '../lib/format'`
- `import { bindSurface } from '../lib/surface'`
- `import { UNAVAILABLE } from '../lib/unavailable'`
- `import { IDLE_PLAYBACK, playbackSupported } from '../state/playback'`
- `import type { PlaybackController, PlaybackView } from '../state/playback'`
- `import type { AppState } from '../state/store'`
- `import type { Screen, UiState } from '../state/ui'`
- *... and 5 more imports*

**Declarations:**

`interface ClipViewProps`
  - `app: AppState`
  - `ui: UiState`
  - `update: UpdateUi`
  - `playback?: PlaybackController`
  - `editor?: EditorApi`
  - `commands?: Commands`
  - `overlay?: boolean`

`interface PlaybackBinding`
  - `controller: PlaybackController`
  - `view: PlaybackView`
  - `blocked: boolean`
  - `canCommand: boolean`
  - `previous: (() => void) | null`
  - `next: (() => void) | null`
  - `fullscreen?: boolean`
  - `toggleFullscreen?: ()=>void`

`const noSubscription = (): (() => void) => () => undefined`

`const idleView = (): PlaybackView => IDLE_PLAYBACK`

`const WORKSPACES:`

`const FRAME =`

`function viewerStatus(`

`function Viewer(`

`function LiveTransport(`

`function Transport(`

`function Watch(`

`function QuickEdit(`

`function Advanced(`

---

## src\Muninn.Web\src\components\CropEditor.tsx

**Language:** TypeScript | **Size:** 2.9 KB | **Lines:** 50

**Imports:**
- `import { useRef, useState } from 'react'`
- `import type { PointerEvent } from 'react'`
- `import type { EditCrop } from '../bridge/types'`

**Declarations:**

`type Part = 'move' | 'nw' | 'ne' | 'sw' | 'se'`

`const even = (n:number) => Math.round(n/2)*2`

`const clamp = (v:number,a:number,b:number)=>Math.max(a,Math.min(b,v))`

`type Props=`

---

## src\Muninn.Web\src\components\EditTimeline.tsx

**Language:** TypeScript | **Size:** 7.6 KB | **Lines:** 122

**Imports:**
- `import { useEffect, useRef, useState } from 'react'`
- `import type { PointerEvent } from 'react'`
- `import type { MediaRange } from '../bridge/types'`

**Declarations:**

`const MIN = .05`

`const clamp = (v: number, lo: number, hi: number) => Math.min(hi, Math.max(lo, v))`

`type Props =`

`type Gesture =`

---

## src\Muninn.Web\src\components\EditorPanel.tsx

**Language:** TypeScript | **Size:** 21.7 KB | **Lines:** 319

**Imports:**
- `import { useEffect, useRef, useState } from 'react'`
- `import type { FormEvent } from 'react'`
- `import type { Clip, EditSelection, EditSource, ExportJob, MediaRange, EditCrop } from '../bridge/types'`
- `import { toErrorInfo } from '../bridge/errors'`
- `import type { EditorApi } from '../state/editor'`
- `import { Icon } from './common'`
- `import { EditTimeline } from './EditTimeline'`
- `import { CropEditor } from './CropEditor'`
- `import { createDraftWrites, draftKey } from '../state/draftWrites'`

**Declarations:**

`const round = (value: number) => Math.round(value * 1000) / 1000`

`interface Props`
  - `clip: Clip`
  - `api: EditorApi`
  - `advanced: boolean`
  - `position: number | null`
  - `seek: (seconds: number) => void`
  - `onReady: (ready: boolean) => void`
  - `onReplaced?: () => void`
  - `drafts?: boolean`
  - `filmstrip?: boolean`
  - `waveforms?: boolean`
  - `preview?: boolean`
  - `blocked?: boolean`

`const active = (j: ExportJob) => ['queued', 'running', 'retrying', 'validating'].includes(j.state)`

---

## src\Muninn.Web\src\components\Gallery.tsx

**Language:** TypeScript | **Size:** 10.4 KB | **Lines:** 295

**Imports:**
- `import type { Clip } from '../bridge/types'`
- `import { groupByDay } from '../lib/format'`
- `import { gridColumns } from '../lib/presentation'`
- `import { UNAVAILABLE } from '../lib/unavailable'`
- `import { PAGE_SIZE } from '../state/store'`
- `import type { AppState } from '../state/store'`
- `import type { ThumbSize, UiState } from '../state/ui'`
- `import { ClipCard } from './ClipCard'`
- `import { Banner, Estate, Icon, UnavailableButton } from './common'`
- `import type { Commands, UpdateUi } from './common'`

**Declarations:**

`interface GalleryProps`
  - `app: AppState`
  - `ui: UiState`
  - `commands: Commands`
  - `update: UpdateUi`
  - `width: number`
  - `sideShown: boolean`
  - `now?: Date`

`const SIZES:`

`function RetryButton(`

`function Skeletons(`

`function Results(`

---

## src\Muninn.Web\src\components\Games.tsx

**Language:** TypeScript | **Size:** 9.6 KB | **Lines:** 268

**Imports:**
- `import type { Game } from '../bridge/types'`
- `import { initial, swatch } from '../lib/format'`
- `import { UNAVAILABLE } from '../lib/unavailable'`
- `import type { AppState } from '../state/store'`
- `import type { GameFilter, UiState } from '../state/ui'`
- `import { Banner, Estate, Icon, UnavailableButton } from './common'`
- `import type { Commands, UpdateUi } from './common'`

**Declarations:**

`interface GamesProps`
  - `app: AppState`
  - `ui: UiState`
  - `commands: Commands`
  - `update: UpdateUi`

`const matchesFilter = (game: Game, filter: GameFilter): boolean => filter === 'all' || (filter === 'on' && game.enabled === true) || (filter === 'off' && game.enabled === false) || (filter === 'unknown' && game.enabled === null)`

`const recordingLabel = (enabled: boolean | null): string => enabled === null ? 'Not reported' : enabled ? 'On' : 'Off'`

`const pillClass = (readiness: string | null): string => readiness?.trim().toLowerCase() === 'ready' ? 'pill ok' : 'pill mute'`

`function GameDetail(`

---

## src\Muninn.Web\src\components\Rail.tsx

**Language:** TypeScript | **Size:** 2.0 KB | **Lines:** 55

**Imports:**
- `import { UNAVAILABLE } from '../lib/unavailable'`
- `import type { Screen, UiState } from '../state/ui'`
- `import { Icon, UnavailableButton } from './common'`
- `import type { UpdateUi } from './common'`

**Declarations:**

---

## src\Muninn.Web\src\components\Settings.tsx

**Language:** TypeScript | **Size:** 12.0 KB | **Lines:** 330

**Imports:**
- `import { useState } from 'react'`
- `import type { SettingChange } from '../bridge/types'`
- `import { OVERLAP_LABELS } from '../lib/format'`
- `import { toErrorInfo } from '../bridge/errors'`
- `import type { SettingsState } from '../bridge/types'`
- `import { captureStatus, themeName } from '../lib/presentation'`
- `import type { ThemeName } from '../lib/presentation'`
- `import { UNAVAILABLE } from '../lib/unavailable'`
- `import type { AppState } from '../state/store'`
- `import type { ThumbSize, UiState } from '../state/ui'`
- *... and 4 more imports*

**Declarations:**

`interface SettingsProps`
  - `app: AppState`
  - `ui: UiState`
  - `commands: Commands`
  - `update: UpdateUi`

`const SIZE_LABELS: [ThumbSize, string][] = [ ['s', 'Small'], ['m', 'Medium'], ['l', 'Large'], ]`

`function Segmented(`

`function LocalControl(`

`function RowControl(`

`function Rows(`

`const THEMES:`

`function ThemeBlock(`

`function DiagnosticsBlock(`

---

## src\Muninn.Web\src\components\Shell.tsx

**Language:** TypeScript | **Size:** 4.7 KB | **Lines:** 115

**Imports:**
- `import type { RefObject } from 'react'`
- `import { appClass, widthClass } from '../lib/presentation'`
- `import type { PlaybackController } from '../state/playback'`
- `import type { AppState } from '../state/store'`
- `import type { UiState } from '../state/ui'`
- `import { CaptureMenu } from './CaptureMenu'`
- `import { ClipView } from './ClipView'`
- `import { EditorJobs } from './EditorPanel'`
- `import type { EditorApi } from '../state/editor'`
- `import { Icon } from './common'`
- *... and 7 more imports*

**Declarations:**

`function noticeMessage(app: AppState): string | null`

`function Notice(`

---

## src\Muninn.Web\src\components\Sidebar.tsx

**Language:** TypeScript | **Size:** 9.5 KB | **Lines:** 224

**Imports:**
- `import { formatSize } from '../lib/format'`
- `import { UNAVAILABLE } from '../lib/unavailable'`
- `import type { AppState } from '../state/store'`
- `import type { GameFilter, UiState } from '../state/ui'`
- `import { Icon, UnavailableButton } from './common'`
- `import type { Commands, UpdateUi } from './common'`
- `import { gameFilterCounts } from './Games'`
- `import { SETTINGS_NAV, SETTINGS_SECTIONS } from './settingsCatalog'`

**Declarations:**

`interface SidebarProps`
  - `app: AppState`
  - `ui: UiState`
  - `commands: Commands`
  - `update: UpdateUi`
  - `narrow: boolean`

`function LibrarySidebar(`

`const GAME_FILTERS:`

`function GamesSidebar(`

`function SettingsSidebar(`

`const SIDE_LABELS =`

---

## src\Muninn.Web\src\components\TitleBar.tsx

**Language:** TypeScript | **Size:** 4.1 KB | **Lines:** 116

**Imports:**
- `import type { RefObject } from 'react'`
- `import { MAX_QUERY_LENGTH } from '../bridge/types'`
- `import type { WindowMethod } from '../bridge/types'`
- `import { captureStatus } from '../lib/presentation'`
- `import { UNAVAILABLE } from '../lib/unavailable'`
- `import type { AppState } from '../state/store'`
- `import type { UiState } from '../state/ui'`
- `import { Icon, UnavailableButton } from './common'`
- `import type { Commands, UpdateUi } from './common'`

**Declarations:**

`interface TitleBarProps`
  - `app: AppState`
  - `ui: UiState`
  - `commands: Commands`
  - `update: UpdateUi`
  - `searchRef?: RefObject<HTMLInputElement>`

`const WINDOW_BUTTONS:`

`function searchContext(`

---

## src\Muninn.Web\src\components\common.tsx

**Language:** TypeScript | **Size:** 3.1 KB | **Lines:** 113

**Imports:**
- `import { useState } from 'react'`
- `import type { CSSProperties, ReactNode } from 'react'`
- `import type { AppStore } from '../state/store'`
- `import type { UiPatch } from '../state/ui'`

**Declarations:**

`interface UnavailableButtonProps`
  - `reason: string`
  - `className?: string`
  - `label?: string`
  - `role?: string`
  - `style?: CSSProperties`
  - `pressed?: boolean`
  - `children?: ReactNode`

`interface EstateProps`
  - `icon?: string`
  - `error?: boolean`
  - `title: string`
  - `children?: ReactNode`
  - `actions?: ReactNode`
  - `role?: 'status' | 'alert'`

---

## src\Muninn.Web\src\components\settingsCatalog.ts

**Language:** TypeScript | **Size:** 8.9 KB | **Lines:** 271

**Imports:**
- `import type { SettingsState } from '../bridge/types'`
- `import { OVERLAP_LABELS } from '../lib/format'`
- `import type { SettingsSectionKey } from '../state/ui'`

**Declarations:**

`const row = (kind: SettingsRow['kind'], label: string, desc?: string, options?: string[]): SettingsRow => (`

`const FPS_OPTIONS = [30, 60, 120, 144]`

`const frameRate: SettingsRow =`

---

## src\Muninn.Web\src\desktop.css

**Language:** CSS | **Size:** 5.2 KB | **Lines:** 48

**Declarations:**

---

## src\Muninn.Web\src\env.d.ts

**Language:** TypeScript | **Size:** 25 B | **Lines:** 1

---

## src\Muninn.Web\src\lib\format.ts

**Language:** TypeScript | **Size:** 3.4 KB | **Lines:** 100

**Imports:**
- `import type { Clip, OverlapMode } from '../bridge/types'`

**Declarations:**

`const dayKey = (date: Date): string => `$`

`const SWATCHES = ['#2f6f4f', '#7c3aed', '#b45309', '#0f766e', '#be185d', '#2563eb', '#64748b', '#9f1239']`

---

## src\Muninn.Web\src\lib\geometry.ts

**Language:** TypeScript | **Size:** 2.8 KB | **Lines:** 79

**Imports:**
- `import type { PlaybackLayout } from '../bridge/types'`

**Declarations:**

`const VIEWPORT_SLACK = 0.5`

`const CLIP_SLACK = 1`

`const dimension = (value: number): number => (Number.isFinite(value) ? Math.max(1, Math.floor(value)) : 1)`

---

## src\Muninn.Web\src\lib\presentation.ts

**Language:** TypeScript | **Size:** 3.1 KB | **Lines:** 83

**Imports:**
- `import type { RecordingState } from '../bridge/types'`
- `import type { ThumbSize, UiState } from '../state/ui'`

**Declarations:**

`const MIN_CARD: Record<ThumbSize, number> =`

`const status = (label: string, title: string, dot: string, chip = ''): CaptureStatus => (`

---

## src\Muninn.Web\src\lib\shortcuts.ts

**Language:** TypeScript | **Size:** 3.3 KB | **Lines:** 62

**Imports:**
- `import { railItems } from '../components/Rail'`
- `import type { UiPatch, UiState } from '../state/ui'`
- `import type { PlaybackAction, PlaybackState } from '../bridge/types'`

**Declarations:**

---

## src\Muninn.Web\src\lib\surface.ts

**Language:** TypeScript | **Size:** 5.1 KB | **Lines:** 150

**Imports:**
- `import type { PlaybackLayout } from '../bridge/types'`
- `import { computeLayout, hiddenLayout } from './geometry'`
- `import type { Box, Viewport } from './geometry'`

**Declarations:**

`const RECHECK_MS = 250`

`const SCROLL_SETTLE_MS = 150`

`const SAMPLES = [0, 0.25, 0.5, 0.75, 1]`

`const SAMPLE_INSET = 2`

---

## src\Muninn.Web\src\lib\unavailable.ts

**Language:** TypeScript | **Size:** 1.5 KB | **Lines:** 27

**Declarations:**

---

## src\Muninn.Web\src\main.tsx

**Language:** TypeScript | **Size:** 1.4 KB | **Lines:** 47

**Imports:**
- `import { StrictMode } from 'react'`
- `import { createRoot } from 'react-dom/client'`
- `import { App } from './App'`
- `import { createBridgeClient, hostPort } from './bridge/client'`
- `import { createAppStore } from './state/store'`
- `import './muninn-v2.css'`
- `import './desktop.css'`

**Declarations:**

`const container = document.getElementById('root')`

`const client = createBridgeClient(hostPort())`

`const store = createAppStore(client)`

`const unsubscribePresented = store.subscribe(() =>`

`const root = createRoot(container)`

---

## src\Muninn.Web\src\muninn-v2.css

**Language:** CSS | **Size:** 79.2 KB | **Lines:** 733

**Declarations:**

---

## src\Muninn.Web\src\state\draftWrites.ts

**Language:** TypeScript | **Size:** 1.2 KB | **Lines:** 23

**Imports:**
- `import type { EditSelection, EditDraft } from '../bridge/types'`

**Declarations:**

---

## src\Muninn.Web\src\state\editor.ts

**Language:** TypeScript | **Size:** 3.7 KB | **Lines:** 69

**Imports:**
- `import type { BridgeClient } from '../bridge/client'`
- `import type { EditSelection, EditSource, ExportJob, EditDraft } from '../bridge/types'`

**Declarations:**

---

## src\Muninn.Web\src\state\playback.ts

**Language:** TypeScript | **Size:** 13.0 KB | **Lines:** 393

**Imports:**
- `import type { BridgeClient } from '../bridge/client'`
- `import { BridgeError, toErrorInfo } from '../bridge/errors'`
- `import type { ErrorInfo } from '../bridge/errors'`
- `import { PLAYBACK_COMMAND_CAPABILITY, PLAYBACK_SESSION_CAPABILITIES } from '../bridge/types'`
- `import type { PlaybackAction, PlaybackLayout, PlaybackState } from '../bridge/types'`

**Declarations:**

`const MAX_POLL_FAILURES = 3`

`const OPEN_TIMEOUT_MS = 10000`

`const READY_TIMEOUT_MS = 10000`

`const STATE_TIMEOUT_MS = 2500`

`const MAX_QUEUED_COMMANDS = 4`

`interface Command`
  - `action: PlaybackAction`
  - `value: number | null`

`interface Session`
  - `id: string`
  - `openAbort: AbortController`
  - `readyTimer: { handle: unknown } | null`
  - `pollAbort: AbortController | null`
  - `invalidated: boolean`
  - `issued: number`
  - `applied: number`
  - `desired: PlaybackLayout | null`
  - `sentKey: string | null`
  - `rejectedKey: string | null`
  - `hiddenSent: boolean`
  - `visibleInFlight: boolean`
  - `timer: { handle: unknown } | null`
  - `polling: boolean`
  - `failures: number`
  - `commanding: boolean`
  - `queue: Command[]`

`const defaultTimers: PlaybackTimers =`

`const isSuperseded = (error: unknown): boolean => error instanceof BridgeError && (error.code === 'cancelled' || error.code === 'disposed')`

`function normalize(action: PlaybackAction, value: number | undefined, media: PlaybackState): Command | null`

---

## src\Muninn.Web\src\state\store.ts

**Language:** TypeScript | **Size:** 14.0 KB | **Lines:** 400

**Imports:**
- `import type { BridgeClient } from '../bridge/client'`
- `import { BridgeError, toErrorInfo } from '../bridge/errors'`
- `import type { ErrorInfo } from '../bridge/errors'`
- `import { MAX_QUERY_LENGTH, THUMBNAIL_CAPABILITY } from '../bridge/types'`
- `import type {
  AppSnapshot,
  BridgeEvent,
  Clip,
  GamesState,
  LibrarySummary,
  LibraryFilter,
  RecordingState,
  SettingsState,
  SortOrder,
  WindowMethod,
} from '../bridge/types'`
- `import { createPlaybackController } from './playback'`
- `import { createEditorApi } from './editor'`
- `import type { EditorApi } from './editor'`
- `import type { PlaybackController } from './playback'`

**Declarations:**

`const emptyPage: PageState =`

`const isSuperseded = (error: unknown): boolean => error instanceof BridgeError && (error.code === 'cancelled' || error.code === 'disposed')`

---

## src\Muninn.Web\src\state\ui.ts

**Language:** TypeScript | **Size:** 1.8 KB | **Lines:** 68

**Imports:**
- `import type { Clip } from '../bridge/types'`

**Declarations:**

---

## src\Muninn.Web\tests\playback.check.mjs

**Language:** JavaScript | **Size:** 19.6 KB | **Lines:** 557

**Imports:**
- `import assert from 'node:assert/strict'`
- `import { after, test } from 'node:test'`
- `import { fileURLToPath } from 'node:url'`
- `import { createElement } from 'react'`
- `import { renderToStaticMarkup } from 'react-dom/server'`
- `import { createServer } from 'vite'`

**Declarations:**

`const server = await createServer(`

`const load = (path) => server.ssrLoadModule(path)`

`const`

`const`

`const`

`const`

`const`

`const`

`const`

`const SESSION = ['playback.open', 'playback.state', 'playback.layout', 'playback.close']`

`const media = (id, extra =`

`const visible = (x = 10) => (`

`const hidden =`

`const settle = () => new Promise((resolve) => setImmediate(resolve))`

`function harness(can = () => true, options =`

`function fakeSurface()`

`const clip =`

`function render(`

`const control = (html, label) =>`

---

## src\Muninn.Web\tsconfig.json

**Language:** JSON | **Size:** 911 B | **Lines:** 23

**Declarations:**

---

## src\Muninn.Web\vite.config.ts

**Language:** TypeScript | **Size:** 566 B | **Lines:** 16

**Imports:**
- `import { defineConfig } from 'vite'`

---

## src\QuickClip\App.Update.cs

**Language:** C# | **Size:** 2.1 KB | **Lines:** 44

**Imports:**
- `System.Windows`
- `QuickClip.Shell`
- `QuickClip.Updates`

**Declarations:**

---

## src\QuickClip\App.xaml.cs

**Language:** C# | **Size:** 18.9 KB | **Lines:** 436

**Imports:**
- `System.Runtime.InteropServices`
- `System.Windows`
- `System.Windows.Threading`
- `QuickClip.Recording`
- `QuickClip.Shell`
- `QuickClip.Themes`

**Declarations:**

---

## src\QuickClip\AppProfile.cs

**Language:** C# | **Size:** 3.4 KB | **Lines:** 63

**Imports:**
- `System.Security.Cryptography`
- `System.Text`

**Declarations:**

---

## src\QuickClip\AppSettings.cs

**Language:** C# | **Size:** 30.8 KB | **Lines:** 562

**Imports:**
- `System.Text.Json`
- `System.Text.Json.Serialization`
- `QuickClip.Recording`
- `QuickClip.Discovery`

**Declarations:**

---

## src\QuickClip\AudioTrack.cs

**Language:** C# | **Size:** 5.9 KB | **Lines:** 161

**Imports:**
- `System.ComponentModel`
- `System.Runtime.CompilerServices`
- `System.Windows.Media`
- `QuickClip.Controls`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\ClipSharing.cs

**Language:** C# | **Size:** 20.7 KB | **Lines:** 367

**Imports:**
- `System.Collections.Specialized`
- `System.Runtime.InteropServices`
- `System.Text.Json`
- `QuickClip.Library`
- `QuickClip.Gallery`
- `System.Windows`
- `QuickClip.Media`
- `QuickClip.Shell`
- `QuickClip.Views`

**Declarations:**

---

## src\QuickClip\Controls\AnimatedReveal.cs

**Language:** C# | **Size:** 2.7 KB | **Lines:** 71

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Media.Animation`

**Declarations:**

---

## src\QuickClip\Controls\AppVolumeControl.xaml.cs

**Language:** C# | **Size:** 3.2 KB | **Lines:** 95

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\Controls\CropController.cs

**Language:** C# | **Size:** 13.6 KB | **Lines:** 309

**Imports:**
- `System.Globalization`
- `System.Text`
- `System.Windows`

**Declarations:**

---

## src\QuickClip\Controls\FullscreenPopup.cs

**Language:** C# | **Size:** 856 B | **Lines:** 20

**Imports:**
- `System.Windows`
- `System.Windows.Controls.Primitives`

**Declarations:**

---

## src\QuickClip\Controls\RecordingAreaPreview.cs

**Language:** C# | **Size:** 2.4 KB | **Lines:** 58

**Imports:**
- `System.Windows`
- `System.Windows.Media`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Controls\ResponsiveCards.cs

**Language:** C# | **Size:** 1.6 KB | **Lines:** 41

**Imports:**
- `System.Windows`
- `System.Windows.Controls`

**Declarations:**

---

## src\QuickClip\Controls\SeekMarkerOverlay.cs

**Language:** C# | **Size:** 2.7 KB | **Lines:** 69

**Imports:**
- `System.Windows`
- `System.Windows.Media`
- `QuickClip.Gallery`

**Declarations:**

---

## src\QuickClip\Controls\SwitchVisual.cs

**Language:** C# | **Size:** 3.4 KB | **Lines:** 55

**Imports:**
- `System.Windows`
- `System.Windows.Media`
- `System.Windows.Media.Animation`

**Declarations:**

---

## src\QuickClip\Controls\TimelineBar.cs

**Language:** C# | **Size:** 13.7 KB | **Lines:** 303

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Input`
- `System.Windows.Media`
- `QuickClip.Gallery`

**Declarations:**

---

## src\QuickClip\Controls\TimelineState.cs

**Language:** C# | **Size:** 11.9 KB | **Lines:** 305

**Imports:**
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Controls\VideoHost.cs

**Language:** C# | **Size:** 13.1 KB | **Lines:** 289

**Imports:**
- `System.Runtime.InteropServices`
- `System.Windows`
- `System.Windows.Interop`

**Declarations:**

---

## src\QuickClip\Controls\WaveformLane.cs

**Language:** C# | **Size:** 13.8 KB | **Lines:** 317

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Media`

**Declarations:**

---

## src\QuickClip\Diagnostics\DevelopmentDiagnostics.cs

**Language:** C# | **Size:** 9.3 KB | **Lines:** 213

**Imports:**
- `System.ComponentModel`
- `System.Diagnostics`
- `System.Reflection`
- `System.Text`
- `System.Windows.Threading`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Diagnostics\DiagnosticBuffer.cs

**Language:** C# | **Size:** 5.3 KB | **Lines:** 130

**Declarations:**

---

## src\QuickClip\Diagnostics\DiagnosticSession.cs

**Language:** C# | **Size:** 21.2 KB | **Lines:** 373

**Imports:**
- `System.Diagnostics`
- `System.IO.Compression`
- `System.Text`
- `System.Text.Json`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Diagnostics\LiveResourceSampler.cs

**Language:** C# | **Size:** 11.1 KB | **Lines:** 194

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.ComponentModel`
- `Microsoft.Win32.SafeHandles`

**Declarations:**

---

## src\QuickClip\Diagnostics\Log.cs

**Language:** C# | **Size:** 7.0 KB | **Lines:** 143

**Imports:**
- `System.Diagnostics.CodeAnalysis`
- `System.Diagnostics`
- `QuickClip.Recording`
- `System.Text.Json`

**Declarations:**

---

## src\QuickClip\Diagnostics\ObsHostMemorySample.cs

**Language:** C# | **Size:** 12.3 KB | **Lines:** 275

**Imports:**
- `System.ComponentModel`
- `System.Globalization`
- `System.Runtime.InteropServices`
- `Microsoft.Win32.SafeHandles`

**Declarations:**

---

## src\QuickClip\Diagnostics\ProcessMemorySample.cs

**Language:** C# | **Size:** 2.7 KB | **Lines:** 52

**Imports:**
- `System.Diagnostics`
- `System.Globalization`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\DiscordPlaceholderImage.cs

**Language:** C# | **Size:** 3.2 KB | **Lines:** 65

**Imports:**
- `System.Runtime.InteropServices`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Discovery`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\Discovery\BattleNetAgentDatabase.cs

**Language:** C# | **Size:** 3.5 KB | **Lines:** 94

**Imports:**
- `System.Text`

**Declarations:**

---

## src\QuickClip\Discovery\CatalogClaims.cs

**Language:** C# | **Size:** 28.3 KB | **Lines:** 436

**Imports:**
- `System.Collections.Immutable`

**Declarations:**

---

## src\QuickClip\Discovery\CatalogPaths.cs

**Language:** C# | **Size:** 9.2 KB | **Lines:** 152

**Declarations:**

---

## src\QuickClip\Discovery\EpicManifestParser.cs

**Language:** C# | **Size:** 2.8 KB | **Lines:** 54

**Imports:**
- `System.Text.Json`

**Declarations:**

---

## src\QuickClip\Discovery\GameCatalogIndex.cs

**Language:** C# | **Size:** 8.6 KB | **Lines:** 142

**Declarations:**

---

## src\QuickClip\Discovery\GameCatalogModels.cs

**Language:** C# | **Size:** 5.1 KB | **Lines:** 106

**Imports:**
- `System.Collections.Immutable`

**Declarations:**

---

## src\QuickClip\Discovery\GameCatalogRefresh.cs

**Language:** C# | **Size:** 1.4 KB | **Lines:** 35

**Declarations:**

---

## src\QuickClip\Discovery\GameCatalogService.cs

**Language:** C# | **Size:** 51.0 KB | **Lines:** 1017

**Imports:**
- `System.Buffers.Binary`
- `System.Collections.Immutable`
- `System.Diagnostics`
- `System.Globalization`
- `System.IO.Enumeration`
- `System.Text`
- `Microsoft.Win32`

**Declarations:**

---

## src\QuickClip\Discovery\GameCatalogSettings.cs

**Language:** C# | **Size:** 12.1 KB | **Lines:** 217

**Imports:**
- `System.Collections.Immutable`

**Declarations:**

---

## src\QuickClip\Discovery\GameDiscoveryCoordinator.cs

**Language:** C# | **Size:** 19.6 KB | **Lines:** 431

**Imports:**
- `System.Collections.Immutable`

**Declarations:**

---

## src\QuickClip\Discovery\GameProfileStore.cs

**Language:** C# | **Size:** 7.5 KB | **Lines:** 171

**Imports:**
- `System.Collections.Immutable`
- `System.Text.Json`
- `System.Text.Json.Nodes`
- `System.Text.Json.Serialization`

**Declarations:**

---

## src\QuickClip\Discovery\GameRecordingPolicy.cs

**Language:** C# | **Size:** 7.7 KB | **Lines:** 135

**Imports:**
- `System.Collections.Immutable`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Discovery\GameRecordingPreset.cs

**Language:** C# | **Size:** 962 B | **Lines:** 22

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Discovery\GogRegistry.cs

**Language:** C# | **Size:** 2.2 KB | **Lines:** 52

**Imports:**
- `System.Globalization`
- `System.Security`
- `Microsoft.Win32`

**Declarations:**

---

## src\QuickClip\Discovery\LauncherDiscovery.cs

**Language:** C# | **Size:** 24.4 KB | **Lines:** 456

**Imports:**
- `System.Buffers.Binary`
- `System.IO.Compression`
- `System.Runtime.InteropServices`
- `System.Text`
- `System.Text.Json`
- `System.Web`
- `System.Xml`
- `System.Xml.Linq`
- `Microsoft.Data.Sqlite`
- `SQLitePCL`

**Declarations:**

---

## src\QuickClip\Discovery\LocalLaunchers.cs

**Language:** C# | **Size:** 10.2 KB | **Lines:** 191

**Imports:**
- `System.Text.RegularExpressions`
- `Microsoft.Win32`

**Declarations:**

---

## src\QuickClip\Discovery\ManualGameInput.cs

**Language:** C# | **Size:** 15.9 KB | **Lines:** 291

**Imports:**
- `System.Collections.Immutable`
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Runtime.InteropServices.ComTypes`
- `System.Text`

**Declarations:**

---

## src\QuickClip\Discovery\RecordingProfileSelection.cs

**Language:** C# | **Size:** 6.2 KB | **Lines:** 99

**Declarations:**

---

## src\QuickClip\Discovery\SharedGameOwnership.cs

**Language:** C# | **Size:** 3.3 KB | **Lines:** 54

**Imports:**
- `System.Collections.Immutable`

**Declarations:**

---

## src\QuickClip\Discovery\SteamManifestParser.cs

**Language:** C# | **Size:** 4.9 KB | **Lines:** 125

**Imports:**
- `System.Collections.Immutable`
- `System.Globalization`

**Declarations:**

---

## src\QuickClip\Discovery\StoreDiscoveryPreferences.cs

**Language:** C# | **Size:** 4.5 KB | **Lines:** 84

**Imports:**
- `System.Collections.Immutable`

**Declarations:**

---

## src\QuickClip\Gallery\ClipAnnotationActions.cs

**Language:** C# | **Size:** 6.0 KB | **Lines:** 124

**Imports:**
- `QuickClip.Library`
- `QuickClip.Views`

**Declarations:**

---

## src\QuickClip\Gallery\ClipDeletion.cs

**Language:** C# | **Size:** 6.0 KB | **Lines:** 136

**Imports:**
- `QuickClip.Shell`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Gallery\ClipDetails.cs

**Language:** C# | **Size:** 7.6 KB | **Lines:** 146

**Imports:**
- `System.Security.Cryptography`
- `System.Text`
- `System.Text.Json`

**Declarations:**

---

## src\QuickClip\Gallery\ClipLibrary.cs

**Language:** C# | **Size:** 26.3 KB | **Lines:** 530

**Imports:**
- `System.Buffers.Binary`
- `System.ComponentModel`
- `System.Diagnostics`
- `System.IO.Enumeration`
- `System.Runtime.CompilerServices`
- `System.Security.Cryptography`
- `System.Text`
- `System.Windows.Media`
- `QuickClip.Media`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\Gallery\ClipNaming.cs

**Language:** C# | **Size:** 6.5 KB | **Lines:** 136

**Imports:**
- `System.Globalization`
- `System.Text.RegularExpressions`

**Declarations:**

---

## src\QuickClip\Gallery\GalleryClipFilter.cs

**Language:** C# | **Size:** 2.2 KB | **Lines:** 44

**Declarations:**

---

## src\QuickClip\Gallery\GalleryCollectionFolder.cs

**Language:** C# | **Size:** 1.4 KB | **Lines:** 27

**Imports:**
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\Gallery\GalleryDayFeed.cs

**Language:** C# | **Size:** 4.7 KB | **Lines:** 100

**Imports:**
- `System.ComponentModel`

**Declarations:**

---

## src\QuickClip\Gallery\GalleryDiskFolders.cs

**Language:** C# | **Size:** 2.7 KB | **Lines:** 52

**Imports:**
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\Gallery\GalleryFolderSort.cs

**Language:** C# | **Size:** 529 B | **Lines:** 9

**Declarations:**

---

## src\QuickClip\Gallery\ProjectMemberRecovery.cs

**Language:** C# | **Size:** 13.2 KB | **Lines:** 234

**Imports:**
- `System.Text.Json`
- `QuickClip.Discovery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Gallery\ProjectMetadataWrite.cs

**Language:** C# | **Size:** 3.2 KB | **Lines:** 69

**Imports:**
- `QuickClip.Library`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Gallery\ProjectWorkspace.cs

**Language:** C# | **Size:** 19.0 KB | **Lines:** 318

**Imports:**
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Gallery\Projects.cs

**Language:** C# | **Size:** 19.9 KB | **Lines:** 390

**Imports:**
- `System.Runtime.InteropServices`
- `System.Text.Json`
- `System.Text`
- `QuickClip.Library`
- `QuickClip.Recording`
- `QuickClip.Media`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\GlobalUsings.cs

**Language:** C# | **Size:** 25 B | **Lines:** 1

---

## src\QuickClip\InterfaceScale.cs

**Language:** C# | **Size:** 1.3 KB | **Lines:** 27

**Imports:**
- `System.Globalization`
- `System.Windows`

**Declarations:**

---

## src\QuickClip\Library\BetaDiskUsage.cs

**Language:** C# | **Size:** 943 B | **Lines:** 19

**Declarations:**

---

## src\QuickClip\Library\ClipEditDraft.cs

**Language:** C# | **Size:** 14.2 KB | **Lines:** 233

**Imports:**
- `System.Text.Json`
- `System.Text.Json.Serialization`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\EditorRecovery.cs

**Language:** C# | **Size:** 2.5 KB | **Lines:** 61

**Imports:**
- `System.Security.Cryptography`
- `System.Text`
- `System.Text.Json`

**Declarations:**

---

## src\QuickClip\Library\ExcludedFolders.cs

**Language:** C# | **Size:** 3.0 KB | **Lines:** 62

**Imports:**
- `QuickClip.Discovery`

**Declarations:**

---

## src\QuickClip\Library\GalleryReadScope.cs

**Language:** C# | **Size:** 3.6 KB | **Lines:** 75

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Gallery`
- `System.Text.Json`

**Declarations:**

---

## src\QuickClip\Library\GameOrganizationSelection.cs

**Language:** C# | **Size:** 1.7 KB | **Lines:** 32

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Gallery`

**Declarations:**

---

## src\QuickClip\Library\LibraryAnnotations.cs

**Language:** C# | **Size:** 11.8 KB | **Lines:** 186

**Imports:**
- `System.Collections.Immutable`
- `Microsoft.Data.Sqlite`
- `QuickClip.Gallery`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryCollectionAssignment.cs

**Language:** C# | **Size:** 7.2 KB | **Lines:** 111

**Imports:**
- `Microsoft.Win32.SafeHandles`
- `QuickClip.Discovery`
- `QuickClip.Gallery`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryCollectionManagement.cs

**Language:** C# | **Size:** 4.1 KB | **Lines:** 73

**Imports:**
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryCollections.cs

**Language:** C# | **Size:** 7.6 KB | **Lines:** 142

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Gallery`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryDatabase.cs

**Language:** C# | **Size:** 22.1 KB | **Lines:** 459

**Imports:**
- `Microsoft.Data.Sqlite`

**Declarations:**

---

## src\QuickClip\Library\LibraryDiscoveredTitleFolders.cs

**Language:** C# | **Size:** 4.2 KB | **Lines:** 78

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Gallery`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryFiles.cs

**Language:** C# | **Size:** 23.3 KB | **Lines:** 448

**Imports:**
- `System.Collections.Immutable`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text`
- `System.Text.Json`
- `Microsoft.Win32.SafeHandles`
- `QuickClip.Discovery`
- `QuickClip.Gallery`

**Declarations:**

---

## src\QuickClip\Library\LibraryGallery.cs

**Language:** C# | **Size:** 14.1 KB | **Lines:** 213

**Imports:**
- `System.Text.Json`
- `Microsoft.Data.Sqlite`
- `QuickClip.Gallery`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryGameStatistics.cs

**Language:** C# | **Size:** 3.8 KB | **Lines:** 65

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Library\LibraryIndex.cs

**Language:** C# | **Size:** 27.9 KB | **Lines:** 488

**Imports:**
- `System.Collections.Immutable`
- `System.Text.Json`
- `Microsoft.Data.Sqlite`
- `QuickClip.Gallery`
- `QuickClip.Library.LibraryDatabase`
- `System.Diagnostics`
- `System.Runtime.CompilerServices`

**Declarations:**

---

## src\QuickClip\Library\LibraryIndexActivity.cs

**Language:** C# | **Size:** 1.2 KB | **Lines:** 30

**Declarations:**

---

## src\QuickClip\Library\LibraryLabelConversion.cs

**Language:** C# | **Size:** 2.8 KB | **Lines:** 44

**Imports:**
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryModels.cs

**Language:** C# | **Size:** 3.3 KB | **Lines:** 66

**Imports:**
- `System.Collections.Immutable`

**Declarations:**

---

## src\QuickClip\Library\LibraryNewBadges.cs

**Language:** C# | **Size:** 4.1 KB | **Lines:** 89

**Imports:**
- `System.Text.Json`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryPhysicalFolderTags.Recovery.cs

**Language:** C# | **Size:** 6.5 KB | **Lines:** 105

**Imports:**
- `System.Text.Json`
- `Microsoft.Data.Sqlite`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryPhysicalFolderTags.cs

**Language:** C# | **Size:** 16.8 KB | **Lines:** 226

**Imports:**
- `Microsoft.Data.Sqlite`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryQueries.cs

**Language:** C# | **Size:** 9.9 KB | **Lines:** 163

**Imports:**
- `System.Collections.Immutable`
- `Microsoft.Data.Sqlite`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryRecordedCollections.cs

**Language:** C# | **Size:** 5.3 KB | **Lines:** 81

**Imports:**
- `Microsoft.Data.Sqlite`
- `QuickClip.Discovery`
- `QuickClip.Gallery`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryReferenceCollections.cs

**Language:** C# | **Size:** 3.6 KB | **Lines:** 61

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryRemux.cs

**Language:** C# | **Size:** 15.0 KB | **Lines:** 234

**Imports:**
- `System.Text.Json`
- `Microsoft.Data.Sqlite`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryRemuxCommit.cs

**Language:** C# | **Size:** 13.7 KB | **Lines:** 203

**Imports:**
- `System.Text.Json`
- `System.Security.Cryptography`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryRemuxProofBindings.cs

**Language:** C# | **Size:** 5.9 KB | **Lines:** 92

**Imports:**
- `System.Text.Json`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Gallery`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryRemuxRestore.cs

**Language:** C# | **Size:** 11.1 KB | **Lines:** 163

**Imports:**
- `System.Text.Json`
- `Microsoft.Data.Sqlite`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryReplayOriginalCleanup.cs

**Language:** C# | **Size:** 11.0 KB | **Lines:** 176

**Imports:**
- `Microsoft.Data.Sqlite`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryReplayStorage.cs

**Language:** C# | **Size:** 13.2 KB | **Lines:** 262

**Imports:**
- `Microsoft.Data.Sqlite`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryReplayUnionSummaries.cs

**Language:** C# | **Size:** 4.4 KB | **Lines:** 74

**Imports:**
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryReplayUnions.cs

**Language:** C# | **Size:** 30.8 KB | **Lines:** 479

**Imports:**
- `Microsoft.Data.Sqlite`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryScopedTags.cs

**Language:** C# | **Size:** 9.7 KB | **Lines:** 180

**Imports:**
- `Microsoft.Data.Sqlite`
- `QuickClip.Discovery`
- `QuickClip.Gallery`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryTagColors.cs

**Language:** C# | **Size:** 1.7 KB | **Lines:** 44

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryTagManagement.cs

**Language:** C# | **Size:** 10.4 KB | **Lines:** 173

**Imports:**
- `Microsoft.Win32.SafeHandles`
- `QuickClip.Gallery`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\LibraryTrash.cs

**Language:** C# | **Size:** 6.6 KB | **Lines:** 84

**Imports:**
- `QuickClip.Media`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\ManagedLibraryArea.cs

**Language:** C# | **Size:** 6.9 KB | **Lines:** 139

**Imports:**
- `System.Text.Json`

**Declarations:**

---

## src\QuickClip\Library\NativeReplayOverlapWorkflow.cs

**Language:** C# | **Size:** 5.1 KB | **Lines:** 96

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\Library\NativeShellStorage.cs

**Language:** C# | **Size:** 9.7 KB | **Lines:** 181

**Imports:**
- `System.Runtime.InteropServices`
- `Microsoft.Win32.SafeHandles`
- `QuickClip.Gallery`

**Declarations:**

---

## src\QuickClip\Library\NativeStorageAccounting.cs

**Language:** C# | **Size:** 7.1 KB | **Lines:** 140

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Recording`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Library\NativeTrashJournal.SharedPreview.cs

**Language:** C# | **Size:** 5.3 KB | **Lines:** 105

**Imports:**
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Library\NativeTrashJournal.cs

**Language:** C# | **Size:** 22.5 KB | **Lines:** 368

**Imports:**
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Library\PersonalLibrary.cs

**Language:** C# | **Size:** 28.6 KB | **Lines:** 495

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Views`

**Declarations:**

---

## src\QuickClip\Library\RangeExportDetails.cs

**Language:** C# | **Size:** 3.0 KB | **Lines:** 56

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Library\RecordingCollections.ObservedVariant.cs

**Language:** C# | **Size:** 7.4 KB | **Lines:** 139

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Library\RecordingCollections.cs

**Language:** C# | **Size:** 6.9 KB | **Lines:** 124

**Imports:**
- `System.Collections.Immutable`
- `QuickClip.Discovery`
- `QuickClip.Gallery`

**Declarations:**

---

## src\QuickClip\Library\RecordingDestinationMedia.cs

**Language:** C# | **Size:** 5.2 KB | **Lines:** 106

**Imports:**
- `System.Collections`
- `System.Globalization`

**Declarations:**

---

## src\QuickClip\Library\ReplayDiskAdmission.cs

**Language:** C# | **Size:** 3.1 KB | **Lines:** 89

**Imports:**
- `System.Diagnostics`

**Declarations:**

---

## src\QuickClip\Library\ReplayStorageJournal.cs

**Language:** C# | **Size:** 31.1 KB | **Lines:** 474

**Imports:**
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Library.LibraryDatabase`

**Declarations:**

---

## src\QuickClip\Library\SaveDeadline.cs

**Language:** C# | **Size:** 511 B | **Lines:** 13

**Declarations:**

---

## src\QuickClip\Library\SavedRecordingFolders.cs

**Language:** C# | **Size:** 3.8 KB | **Lines:** 79

**Imports:**
- `QuickClip.Gallery`

**Declarations:**

---

## src\QuickClip\Library\TrashRetentionPolicy.cs

**Language:** C# | **Size:** 670 B | **Lines:** 17

**Declarations:**

---

## src\QuickClip\MainWindow.Activity.cs

**Language:** C# | **Size:** 2.6 KB | **Lines:** 56

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\MainWindow.Chrome.cs

**Language:** C# | **Size:** 7.7 KB | **Lines:** 168

**Imports:**
- `System.Runtime.InteropServices`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Interop`
- `System.Windows.Shell`

**Declarations:**

---

## src\QuickClip\MainWindow.GalleryOpen.cs

**Language:** C# | **Size:** 18.9 KB | **Lines:** 411

**Imports:**
- `System.Diagnostics`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Documents`
- `System.Windows.Media`
- `System.Windows.Media.Animation`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QuickClip.Gallery`
- *... and 3 more imports*

**Declarations:**

---

## src\QuickClip\MainWindow.MediaJobs.cs

**Language:** C# | **Size:** 5.0 KB | **Lines:** 114

**Imports:**
- `System.Diagnostics`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `QuickClip.Media`
- `QuickClip.Views`

**Declarations:**

---

## src\QuickClip\MainWindow.Render.cs

**Language:** C# | **Size:** 51.5 KB | **Lines:** 860

**Imports:**
- `System.Diagnostics`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Documents`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Gallery`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\MainWindow.xaml.cs

**Language:** C# | **Size:** 23.4 KB | **Lines:** 587

**Imports:**
- `System.ComponentModel`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Media.Animation`
- `System.Windows.Threading`
- `QuickClip.Recording`
- `QuickClip.Shell`
- `QuickClip.Updates`
- `QuickClip.Views`

**Declarations:**

---

## src\QuickClip\Media\AddedSound.cs

**Language:** C# | **Size:** 3.7 KB | **Lines:** 69

**Imports:**
- `System.Globalization`

**Declarations:**

---

## src\QuickClip\Media\EditorExportService.Execution.cs

**Language:** C# | **Size:** 1.7 KB | **Lines:** 35

**Imports:**
- `QuickClip.Gallery`

**Declarations:**

---

## src\QuickClip\Media\EditorExportService.cs

**Language:** C# | **Size:** 12.1 KB | **Lines:** 196

**Imports:**
- `QuickClip.Gallery`

**Declarations:**

---

## src\QuickClip\Media\EditorParts.cs

**Language:** C# | **Size:** 4.9 KB | **Lines:** 91

**Imports:**
- `System.Text.Json.Serialization`

**Declarations:**

---

## src\QuickClip\Media\EditorReplacement.cs

**Language:** C# | **Size:** 14.8 KB | **Lines:** 272

**Imports:**
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Media\EditorSound.cs

**Language:** C# | **Size:** 10.3 KB | **Lines:** 159

**Imports:**
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\Media\Export.cs

**Language:** C# | **Size:** 32.6 KB | **Lines:** 630

**Imports:**
- `System.Diagnostics`
- `System.Globalization`
- `System.Text`

**Declarations:**

---

## src\QuickClip\Media\ExportProcessScope.cs

**Language:** C# | **Size:** 2.6 KB | **Lines:** 70

**Imports:**
- `System.ComponentModel`
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `Microsoft.Win32.SafeHandles`

**Declarations:**

---

## src\QuickClip\Media\ExternalSoundWaveform.cs

**Language:** C# | **Size:** 3.3 KB | **Lines:** 63

**Imports:**
- `System.Diagnostics`

**Declarations:**

---

## src\QuickClip\Media\Formats.cs

**Language:** C# | **Size:** 13.0 KB | **Lines:** 209

**Declarations:**

---

## src\QuickClip\Media\FrameScreenshots.cs

**Language:** C# | **Size:** 8.4 KB | **Lines:** 143

**Imports:**
- `System.Globalization`
- `System.Text.Json`
- `System.Windows.Media.Imaging`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Media\LanShareSession.cs

**Language:** C# | **Size:** 17.1 KB | **Lines:** 322

**Imports:**
- `System.Globalization`
- `System.IO.Compression`
- `System.Net`
- `System.Net.NetworkInformation`
- `System.Net.Sockets`
- `System.Security.Cryptography`
- `System.Text`
- `Microsoft.Win32.SafeHandles`

**Declarations:**

---

## src\QuickClip\Media\MediaInfo.cs

**Language:** C# | **Size:** 18.4 KB | **Lines:** 366

**Imports:**
- `System.Globalization`
- `System.Text.Json`

**Declarations:**

---

## src\QuickClip\Media\MediaJobReveal.cs

**Language:** C# | **Size:** 2.2 KB | **Lines:** 45

**Imports:**
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Media\MediaJobs.cs

**Language:** C# | **Size:** 18.3 KB | **Lines:** 392

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\Media\MediaOwnership.cs

**Language:** C# | **Size:** 8.1 KB | **Lines:** 201

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Media\MediaProbeCache.cs

**Language:** C# | **Size:** 2.3 KB | **Lines:** 64

**Imports:**
- `System.Diagnostics.CodeAnalysis`

**Declarations:**

---

## src\QuickClip\Media\MediaProcessing.cs

**Language:** C# | **Size:** 9.1 KB | **Lines:** 188

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Recording`
- `System.Text.Json`

**Declarations:**

---

## src\QuickClip\Media\MediaRange.cs

**Language:** C# | **Size:** 6.2 KB | **Lines:** 131

**Imports:**
- `System.Text.Json.Serialization`

**Declarations:**

---

## src\QuickClip\Media\MediaRemux.cs

**Language:** C# | **Size:** 17.5 KB | **Lines:** 307

**Imports:**
- `System.Globalization`
- `System.Runtime.CompilerServices`
- `System.Security.Cryptography`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Media\MediaRemuxAacEdits.cs

**Language:** C# | **Size:** 16.1 KB | **Lines:** 333

**Imports:**
- `System.Buffers.Binary`

**Declarations:**

---

## src\QuickClip\Media\MediaRemuxProof.cs

**Language:** C# | **Size:** 6.4 KB | **Lines:** 109

**Imports:**
- `System.Security.Cryptography`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Media\MediaRemuxVerification.cs

**Language:** C# | **Size:** 23.4 KB | **Lines:** 419

**Imports:**
- `System.Buffers.Binary`
- `System.Diagnostics`
- `System.Globalization`
- `System.Security.Cryptography`
- `System.Text`

**Declarations:**

---

## src\QuickClip\Media\Montage.cs

**Language:** C# | **Size:** 9.6 KB | **Lines:** 193

**Imports:**
- `System.Globalization`
- `System.Text`

**Declarations:**

---

## src\QuickClip\Media\MontagePublication.cs

**Language:** C# | **Size:** 3.6 KB | **Lines:** 68

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Media\MotionBlur.cs

**Language:** C# | **Size:** 2.5 KB | **Lines:** 43

**Imports:**
- `System.Globalization`

**Declarations:**

---

## src\QuickClip\Media\MultiRangeExportGraph.cs

**Language:** C# | **Size:** 7.3 KB | **Lines:** 137

**Imports:**
- `System.Globalization`
- `System.Text`

**Declarations:**

---

## src\QuickClip\Media\ShareCopy.cs

**Language:** C# | **Size:** 4.8 KB | **Lines:** 96

**Declarations:**

---

## src\QuickClip\Media\ShareDestination.cs

**Language:** C# | **Size:** 4.9 KB | **Lines:** 68

**Declarations:**

---

## src\QuickClip\Media\TargetSizeExport.cs

**Language:** C# | **Size:** 7.9 KB | **Lines:** 147

**Declarations:**

---

## src\QuickClip\Media\VerifiedWaveformCache.cs

**Language:** C# | **Size:** 1.8 KB | **Lines:** 48

**Declarations:**

---

## src\QuickClip\Media\Waveform.cs

**Language:** C# | **Size:** 9.7 KB | **Lines:** 225

**Imports:**
- `System.Diagnostics`
- `System.Globalization`
- `System.Text`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Mpv\MpvMontagePreview.cs

**Language:** C# | **Size:** 13.0 KB | **Lines:** 241

**Imports:**
- `System.Runtime.InteropServices`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Mpv.MpvNative`

**Declarations:**

---

## src\QuickClip\Mpv\MpvNative.cs

**Language:** C# | **Size:** 5.0 KB | **Lines:** 149

**Imports:**
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Mpv\MpvPlayer.cs

**Language:** C# | **Size:** 17.0 KB | **Lines:** 418

**Imports:**
- `System.Globalization`
- `System.Runtime.InteropServices`
- `System.Windows`
- `QuickClip.Themes`
- `QuickClip.Mpv.MpvNative`

**Declarations:**

---

## src\QuickClip\Mpv\MpvRetainedControls.cs

**Language:** C# | **Size:** 2.6 KB | **Lines:** 59

**Imports:**
- `System.Globalization`

**Declarations:**

---

## src\QuickClip\Mpv\MpvSoftwarePreview.cs

**Language:** C# | **Size:** 5.7 KB | **Lines:** 94

**Imports:**
- `System.Runtime.InteropServices`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Web`
- `QuickClip.Mpv.MpvNative`

**Declarations:**

---

## src\QuickClip\Mpv\PreviewAudio.cs

**Language:** C# | **Size:** 4.3 KB | **Lines:** 88

**Imports:**
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Mpv\VideoPreviewZoom.cs

**Language:** C# | **Size:** 3.2 KB | **Lines:** 66

**Declarations:**

---

## src\QuickClip\Mpv\VideoPreviewZoomController.cs

**Language:** C# | **Size:** 4.8 KB | **Lines:** 123

**Imports:**
- `System.Globalization`
- `System.Windows.Input`
- `QuickClip.Controls`

**Declarations:**

---

## src\QuickClip\NativeUi\BetaLibraryPresentation.cs

**Language:** C# | **Size:** 4.8 KB | **Lines:** 98

**Imports:**
- `QuickClip.Web`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\NativeUi\EditorLayout.cs

**Language:** C# | **Size:** 16.7 KB | **Lines:** 280

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Media.Animation`

**Declarations:**

---

## src\QuickClip\NativeUi\GalleryHoverLifetime.cs

**Language:** C# | **Size:** 2.8 KB | **Lines:** 72

**Imports:**
- `System.Windows.Threading`

**Declarations:**

---

## src\QuickClip\NativeUi\LayoutMotion.cs

**Language:** C# | **Size:** 3.1 KB | **Lines:** 69

**Imports:**
- `System.Windows`
- `System.Windows.Media`

**Declarations:**

---

## src\QuickClip\NativeUi\ModeSelector.cs

**Language:** C# | **Size:** 4.2 KB | **Lines:** 75

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Media.Animation`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeActivityPanel.cs

**Language:** C# | **Size:** 12.9 KB | **Lines:** 230

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Controls.Primitives`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeBannerSample.cs

**Language:** C# | **Size:** 7.9 KB | **Lines:** 174

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeCaptureStatus.cs

**Language:** C# | **Size:** 4.2 KB | **Lines:** 92

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Automation.Peers`
- `System.Windows.Automation.Provider`
- `System.Windows.Controls`
- `System.Windows.Input`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeCropEditor.cs

**Language:** C# | **Size:** 9.9 KB | **Lines:** 208

**Imports:**
- `System`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Automation.Peers`
- `System.Windows.Input`
- `System.Windows.Media`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeCustomThemeCard.Authoring.cs

**Language:** C# | **Size:** 21.0 KB | **Lines:** 463

**Imports:**
- `System.Collections.Immutable`
- `System.Globalization`
- `System.IO`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Media`
- `QuickClip.Themes`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeCustomThemeCard.Files.cs

**Language:** C# | **Size:** 19.6 KB | **Lines:** 412

**Imports:**
- `System.IO`
- `System.Runtime.InteropServices`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `QuickClip.Themes`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeCustomThemeCard.cs

**Language:** C# | **Size:** 17.3 KB | **Lines:** 362

**Imports:**
- `System.ComponentModel`
- `System.IO`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `QuickClip.Themes`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeDiscordSettings.cs

**Language:** C# | **Size:** 31.7 KB | **Lines:** 500

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QuickClip.Recording`
- `QuickClip.Recording.Companion`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeEditView.cs

**Language:** C# | **Size:** 107.7 KB | **Lines:** 1410

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `QuickClip.Media`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeExternalSoundLane.cs

**Language:** C# | **Size:** 7.6 KB | **Lines:** 144

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Input`
- `System.Windows.Media`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeFileDropLease.cs

**Language:** C# | **Size:** 3.6 KB | **Lines:** 76

**Imports:**
- `System.Windows`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeGainMath.cs

**Language:** C# | **Size:** 1.7 KB | **Lines:** 37

**Imports:**
- `System.Globalization`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeGalleryWatcher.cs

**Language:** C# | **Size:** 7.9 KB | **Lines:** 180

**Imports:**
- `System.IO`
- `System.Threading`
- `QuickClip.Gallery`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeGameActions.cs

**Language:** C# | **Size:** 38.2 KB | **Lines:** 569

**Imports:**
- `System.Collections.Immutable`
- `System.Globalization`
- `System.IO`
- `System.Text.Json`
- `System.Windows`
- `System.Windows.Controls`
- `Microsoft.Win32`
- `QuickClip.Discovery`
- `QuickClip.Recording`
- `QuickClip.Media`
- *... and 1 more imports*

**Declarations:**

---

## src\QuickClip\NativeUi\NativeGameArtwork.cs

**Language:** C# | **Size:** 16.4 KB | **Lines:** 267

**Imports:**
- `System.IO`
- `System.Runtime.InteropServices`
- `System.Runtime.InteropServices.ComTypes`
- `System.Text`
- `System.Text.Json`
- `System.Windows`
- `System.Windows.Interop`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `Microsoft.Win32`
- *... and 1 more imports*

**Declarations:**

---

## src\QuickClip\NativeUi\NativeGamePresentation.cs

**Language:** C# | **Size:** 2.6 KB | **Lines:** 48

**Imports:**
- `System.Windows.Media`
- `QuickClip.Discovery`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeGameProfileDialog.cs

**Language:** C# | **Size:** 30.5 KB | **Lines:** 462

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Automation.Peers`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `QuickClip.Discovery`
- `QuickClip.Recording`
- `QuickClip.Media`
- *... and 1 more imports*

**Declarations:**

---

## src\QuickClip\NativeUi\NativeGamesView.cs

**Language:** C# | **Size:** 117.0 KB | **Lines:** 1694

**Imports:**
- `System.Collections.ObjectModel`
- `System.ComponentModel`
- `System.Globalization`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Automation.Peers`
- `System.Windows.Automation.Provider`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Data`
- *... and 5 more imports*

**Declarations:**

---

## src\QuickClip\NativeUi\NativeJobStorageBanners.cs

**Language:** C# | **Size:** 10.8 KB | **Lines:** 208

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Automation`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Shell`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeLibrarySession.Copy.cs

**Language:** C# | **Size:** 8.5 KB | **Lines:** 148

**Imports:**
- `System.Security.Cryptography`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeLibrarySession.DragOut.cs

**Language:** C# | **Size:** 5.6 KB | **Lines:** 97

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeLibrarySession.Overlap.cs

**Language:** C# | **Size:** 2.8 KB | **Lines:** 56

**Imports:**
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeLibrarySession.PhysicalFolderTags.cs

**Language:** C# | **Size:** 1.5 KB | **Lines:** 37

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeLibrarySession.Remux.cs

**Language:** C# | **Size:** 6.2 KB | **Lines:** 109

**Imports:**
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeLibrarySession.ShellStorage.cs

**Language:** C# | **Size:** 1.9 KB | **Lines:** 41

**Imports:**
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeLibrarySession.TagOrganization.cs

**Language:** C# | **Size:** 3.3 KB | **Lines:** 66

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeLibrarySession.cs

**Language:** C# | **Size:** 34.9 KB | **Lines:** 529

**Imports:**
- `QuickClip.Web`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Gallery`
- `System.Windows.Media.Imaging`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeLiveReorder.cs

**Language:** C# | **Size:** 27.1 KB | **Lines:** 572

**Imports:**
- `System.Collections.Specialized`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Data`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Threading`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeMediaActionStrip.cs

**Language:** C# | **Size:** 2.4 KB | **Lines:** 50

**Imports:**
- `System.Windows`
- `System.Windows.Controls`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeMediaHeaderLayout.cs

**Language:** C# | **Size:** 2.3 KB | **Lines:** 48

**Imports:**
- `System.Windows`
- `System.Windows.Controls`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeMontagePreview.cs

**Language:** C# | **Size:** 7.4 KB | **Lines:** 154

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `System.Windows.Input`
- `System.Windows.Threading`
- `QuickClip.Gallery`
- `QuickClip.Mpv`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeOverlapModel.cs

**Language:** C# | **Size:** 7.0 KB | **Lines:** 130

**Imports:**
- `System.Globalization`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\NativeUi\NativePointerSlider.cs

**Language:** C# | **Size:** 3.5 KB | **Lines:** 92

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`

**Declarations:**

---

## src\QuickClip\NativeUi\NativePopupPlacement.cs

**Language:** C# | **Size:** 971 B | **Lines:** 23

**Imports:**
- `System.Windows`

**Declarations:**

---

## src\QuickClip\NativeUi\NativePreviewGate.cs

**Language:** C# | **Size:** 7.6 KB | **Lines:** 156

**Imports:**
- `System.IO`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeProjectClipChooser.cs

**Language:** C# | **Size:** 15.7 KB | **Lines:** 246

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Data`
- `System.Windows.Input`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeRecordingPreviewPopover.Presentation.cs

**Language:** C# | **Size:** 15.0 KB | **Lines:** 199

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Shapes`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeRecordingPreviewPopover.cs

**Language:** C# | **Size:** 26.6 KB | **Lines:** 577

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeReplayDuration.cs

**Language:** C# | **Size:** 1.1 KB | **Lines:** 29

**Imports:**
- `System.Globalization`
- `System.Windows.Automation`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeRetainedPlayer.cs

**Language:** C# | **Size:** 7.2 KB | **Lines:** 117

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QuickClip.Mpv`
- `QuickClip.Gallery`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingCommit.cs

**Language:** C# | **Size:** 1.5 KB | **Lines:** 35

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsInfoButton.cs

**Language:** C# | **Size:** 5.8 KB | **Lines:** 133

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.Audio.cs

**Language:** C# | **Size:** 40.8 KB | **Lines:** 644

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Threading`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.CaptureMethods.cs

**Language:** C# | **Size:** 9.4 KB | **Lines:** 164

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.DiagnosticEvents.cs

**Language:** C# | **Size:** 11.3 KB | **Lines:** 240

**Imports:**
- `System.Runtime.InteropServices`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Threading`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.DiagnosticHistory.cs

**Language:** C# | **Size:** 6.1 KB | **Lines:** 104

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.Discord.cs

**Language:** C# | **Size:** 714 B | **Lines:** 18

**Imports:**
- `System.Windows`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.Displays.cs

**Language:** C# | **Size:** 26.8 KB | **Lines:** 484

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.ExcludedFolders.cs

**Language:** C# | **Size:** 6.0 KB | **Lines:** 120

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `Microsoft.Win32`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.ExternalPlayer.cs

**Language:** C# | **Size:** 6.3 KB | **Lines:** 121

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.Feedback.cs

**Language:** C# | **Size:** 120.1 KB | **Lines:** 2092

**Imports:**
- `System.Globalization`
- `System.IO`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Threading`
- `QuickClip.Recording`
- *... and 1 more imports*

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.FeedbackSamples.cs

**Language:** C# | **Size:** 25.7 KB | **Lines:** 512

**Imports:**
- `System.Buffers.Binary`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.FeedbackServices.cs

**Language:** C# | **Size:** 5.7 KB | **Lines:** 122

**Imports:**
- `System.IO`
- `System.Windows`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.LibraryPreferences.cs

**Language:** C# | **Size:** 17.7 KB | **Lines:** 289

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.MicrophoneCheck.cs

**Language:** C# | **Size:** 12.3 KB | **Lines:** 238

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Threading`
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.Presentation.cs

**Language:** C# | **Size:** 59.2 KB | **Lines:** 1237

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Media.Animation`
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.RecommendedQuality.cs

**Language:** C# | **Size:** 6.2 KB | **Lines:** 123

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.RecordingBindings.cs

**Language:** C# | **Size:** 81.2 KB | **Lines:** 1403

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QuickClip.Media`
- *... and 2 more imports*

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.RecordingManualDesktop.cs

**Language:** C# | **Size:** 6.1 KB | **Lines:** 135

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.Remaining.cs

**Language:** C# | **Size:** 15.9 KB | **Lines:** 321

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Input`
- `QuickClip.Library`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.ServiceBindings.cs

**Language:** C# | **Size:** 21.4 KB | **Lines:** 417

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Automation.Peers`
- `System.Windows.Controls`
- `System.Windows.Threading`
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.Setup.cs

**Language:** C# | **Size:** 33.6 KB | **Lines:** 634

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `QuickClip.Views`
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.Sizing.cs

**Language:** C# | **Size:** 5.2 KB | **Lines:** 93

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.Status.cs

**Language:** C# | **Size:** 6.3 KB | **Lines:** 117

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.Themes.cs

**Language:** C# | **Size:** 2.0 KB | **Lines:** 38

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.Updates.cs

**Language:** C# | **Size:** 6.8 KB | **Lines:** 147

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `QuickClip.Updates`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.Utilities.cs

**Language:** C# | **Size:** 15.8 KB | **Lines:** 259

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `QuickClip.Recording`
- `QuickClip.Discovery`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSettingsView.cs

**Language:** C# | **Size:** 89.4 KB | **Lines:** 1778

**Imports:**
- `System`
- `System.Collections.Generic`
- `System.Globalization`
- `System.Linq`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Automation.Peers`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- *... and 2 more imports*

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSetupRipple.cs

**Language:** C# | **Size:** 5.4 KB | **Lines:** 120

**Imports:**
- `System.ComponentModel`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Documents`
- `System.Windows.Media`
- `System.Windows.Media.Animation`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeShellActivity.cs

**Language:** C# | **Size:** 5.3 KB | **Lines:** 85

**Imports:**
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Updates`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeShellSection.cs

**Language:** C# | **Size:** 6.2 KB | **Lines:** 133

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `System.Windows.Media.Animation`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeSoundWaveform.cs

**Language:** C# | **Size:** 3.2 KB | **Lines:** 76

**Imports:**
- `System.IO`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeThemeAuthoring.cs

**Language:** C# | **Size:** 27.0 KB | **Lines:** 552

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Media`
- `QuickClip.Themes`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeThemeCardLayout.cs

**Language:** C# | **Size:** 9.5 KB | **Lines:** 226

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `QuickClip.Themes`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeThemeDraft.cs

**Language:** C# | **Size:** 3.0 KB | **Lines:** 105

**Imports:**
- `QuickClip.Themes`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeThemeInspector.cs

**Language:** C# | **Size:** 14.8 KB | **Lines:** 257

**Imports:**
- `System.ComponentModel`
- `System.Globalization`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Data`
- `System.Windows.Media`
- `QuickClip.Themes`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeThemePreferences.cs

**Language:** C# | **Size:** 17.9 KB | **Lines:** 287

**Imports:**
- `System.IO`
- `System.Text`
- `System.Text.Json`
- `System.Net`
- `System.Globalization`
- `System.Windows`
- `System.Windows.Media`
- `QuickClip.Themes`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeThemeSample.cs

**Language:** C# | **Size:** 15.6 KB | **Lines:** 353

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Automation.Peers`
- `System.Windows.Automation.Provider`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Media`
- `QuickClip.Themes`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeTimeline.cs

**Language:** C# | **Size:** 44.1 KB | **Lines:** 758

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Automation.Peers`
- `System.Windows.Automation.Provider`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Media.Animation`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeTrashWorkspace.cs

**Language:** C# | **Size:** 34.1 KB | **Lines:** 547

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `QuickClip.Mpv`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.Activity.cs

**Language:** C# | **Size:** 31.2 KB | **Lines:** 520

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Shapes`
- `System.Windows.Automation`
- `System.Windows.Media.Animation`
- `System.Windows.Threading`
- `QuickClip.Library`
- *... and 4 more imports*

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.AddedSound.cs

**Language:** C# | **Size:** 7.9 KB | **Lines:** 145

**Imports:**
- `System.IO`
- `QuickClip.Media`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.Chrome.cs

**Language:** C# | **Size:** 7.3 KB | **Lines:** 142

**Imports:**
- `System.Windows`
- `System.Windows.Shell`
- `System.Windows.Controls`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.ClipDetails.cs

**Language:** C# | **Size:** 6.7 KB | **Lines:** 82

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Gallery`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.Collections.cs

**Language:** C# | **Size:** 48.0 KB | **Lines:** 618

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Discovery`
- `System.Collections.Immutable`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.Copy.cs

**Language:** C# | **Size:** 1.4 KB | **Lines:** 26

**Imports:**
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.Destination.cs

**Language:** C# | **Size:** 4.5 KB | **Lines:** 67

**Imports:**
- `System.Diagnostics`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.DragOut.cs

**Language:** C# | **Size:** 4.3 KB | **Lines:** 95

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.ExternalPlayer.cs

**Language:** C# | **Size:** 5.1 KB | **Lines:** 107

**Imports:**
- `System.ComponentModel`
- `System.Diagnostics`
- `System.Windows.Controls`
- `QuickClip.Media`
- `QuickClip.Shell`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.FolderOverview.cs

**Language:** C# | **Size:** 6.4 KB | **Lines:** 111

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.GalleryDesign.cs

**Language:** C# | **Size:** 12.7 KB | **Lines:** 217

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media.Animation`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Input`
- `System.Diagnostics`
- `QuickClip.Web`
- `QuickClip.Gallery`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.GalleryHover.cs

**Language:** C# | **Size:** 4.6 KB | **Lines:** 76

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Shapes`
- `System.Windows.Threading`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.GalleryWatch.cs

**Language:** C# | **Size:** 2.1 KB | **Lines:** 45

**Imports:**
- `System.Windows.Threading`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.GalleryZoom.cs

**Language:** C# | **Size:** 7.4 KB | **Lines:** 139

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Threading`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.GameClipRouting.cs

**Language:** C# | **Size:** 1.4 KB | **Lines:** 35

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.GameOrganization.cs

**Language:** C# | **Size:** 5.1 KB | **Lines:** 97

**Imports:**
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.GameSaveLocation.cs

**Language:** C# | **Size:** 9.6 KB | **Lines:** 148

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`
- `Microsoft.Win32`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.GameStatistics.cs

**Language:** C# | **Size:** 7.8 KB | **Lines:** 134

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Library`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.LibraryDialogLayout.cs

**Language:** C# | **Size:** 3.4 KB | **Lines:** 62

**Imports:**
- `System.Windows`
- `System.Windows.Controls`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.LibraryRecovery.cs

**Language:** C# | **Size:** 9.2 KB | **Lines:** 149

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.LiveResources.cs

**Language:** C# | **Size:** 3.3 KB | **Lines:** 66

**Imports:**
- `System.Windows`
- `System.Windows.Controls`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.Media.cs

**Language:** C# | **Size:** 79.9 KB | **Lines:** 1155

**Imports:**
- `System.ComponentModel`
- `System.Runtime.InteropServices`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Automation`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `System.Windows.Input`
- `System.Windows.Interop`
- `System.Windows.Threading`
- *... and 2 more imports*

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.NewBadges.cs

**Language:** C# | **Size:** 9.6 KB | **Lines:** 174

**Imports:**
- `System.Diagnostics`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Threading`
- `QuickClip.Library`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.Operations.cs

**Language:** C# | **Size:** 56.2 KB | **Lines:** 831

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Media.Animation`
- `System.Windows.Threading`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.OverlapContext.cs

**Language:** C# | **Size:** 17.6 KB | **Lines:** 297

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Documents`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Library`
- `QuickClip.Recording`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.OverlapReview.cs

**Language:** C# | **Size:** 40.5 KB | **Lines:** 675

**Imports:**
- `System.Globalization`
- `System.IO`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Shapes`
- `QuickClip.Library`
- *... and 3 more imports*

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.Overlay.cs

**Language:** C# | **Size:** 13.1 KB | **Lines:** 219

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Media.Animation`
- `System.Windows.Automation.Peers`
- `System.Windows.Shell`
- `System.Windows.Threading`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.Phone.cs

**Language:** C# | **Size:** 7.9 KB | **Lines:** 122

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QRCoder`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.PhysicalFolderTags.cs

**Language:** C# | **Size:** 9.3 KB | **Lines:** 144

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.PlaybackMotion.cs

**Language:** C# | **Size:** 12.5 KB | **Lines:** 256

**Imports:**
- `System.Diagnostics`
- `System.Windows.Media`
- `QuickClip.Media`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.Projects.cs

**Language:** C# | **Size:** 22.1 KB | **Lines:** 330

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.Qualification.cs

**Language:** C# | **Size:** 117.7 KB | **Lines:** 1242

**Imports:**
- `System.Diagnostics`
- `System.IO`
- `System.Text.Json`
- `System.Windows`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Media`
- `QuickClip.Discovery`
- `System.Windows.Controls`
- `System.Windows.Automation`
- *... and 2 more imports*

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.Recorder.cs

**Language:** C# | **Size:** 17.2 KB | **Lines:** 341

**Imports:**
- `System.Windows`
- `System.Windows.Media`
- `System.Windows.Media.Animation`
- `System.Windows.Controls`
- `System.Windows.Shapes`
- `System.Windows.Threading`
- `QuickClip.Media`
- `QuickClip.Library`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.ReferenceCollections.cs

**Language:** C# | **Size:** 10.3 KB | **Lines:** 135

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.Remux.cs

**Language:** C# | **Size:** 9.6 KB | **Lines:** 164

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.Screenshots.cs

**Language:** C# | **Size:** 7.3 KB | **Lines:** 127

**Imports:**
- `System.Collections.Specialized`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.StorageFooter.cs

**Language:** C# | **Size:** 4.5 KB | **Lines:** 90

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.TagOrganization.cs

**Language:** C# | **Size:** 10.2 KB | **Lines:** 160

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.Toast.cs

**Language:** C# | **Size:** 564 B | **Lines:** 21

**Imports:**
- `System.Windows`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.VideoCrop.cs

**Language:** C# | **Size:** 4.4 KB | **Lines:** 114

**Imports:**
- `QuickClip.Controls`
- `QuickClip.Media`
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.Workspaces.cs

**Language:** C# | **Size:** 12.8 KB | **Lines:** 220

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Threading`
- `QuickClip.Discovery`
- `QuickClip.Recording`
- `QuickClip.Views`

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWindow.xaml.cs

**Language:** C# | **Size:** 104.4 KB | **Lines:** 1495

**Imports:**
- `System.Collections.ObjectModel`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Media.Animation`
- `System.Windows.Media.Imaging`
- `System.Windows.Shapes`
- *... and 2 more imports*

**Declarations:**

---

## src\QuickClip\NativeUi\NativeWorkspaceContracts.cs

**Language:** C# | **Size:** 340 B | **Lines:** 3

**Declarations:**

---

## src\QuickClip\NativeUi\ResizeContinuityOracle.cs

**Language:** C# | **Size:** 2.2 KB | **Lines:** 41

**Imports:**
- `QuickClip.Web`

**Declarations:**

---

## src\QuickClip\NativeUi\TimelineViewport.cs

**Language:** C# | **Size:** 2.9 KB | **Lines:** 83

**Imports:**
- `System`

**Declarations:**

---

## src\QuickClip\NativeUi\VIcon.cs

**Language:** C# | **Size:** 20.3 KB | **Lines:** 106

**Imports:**
- `System.Windows`

**Declarations:**

---

## src\QuickClip\NativeUi\WatchView.xaml.cs

**Language:** C# | **Size:** 48.2 KB | **Lines:** 701

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\NativeUi\WaveformBins.cs

**Language:** C# | **Size:** 1.5 KB | **Lines:** 53

**Imports:**
- `System`

**Declarations:**

---

## src\QuickClip\Recording\AudioRouting.cs

**Language:** C# | **Size:** 11.2 KB | **Lines:** 206

**Declarations:**

---

## src\QuickClip\Recording\AudioRoutingPreferences.cs

**Language:** C# | **Size:** 2.0 KB | **Lines:** 39

**Declarations:**

---

## src\QuickClip\Recording\AudioSourcePlan.cs

**Language:** C# | **Size:** 2.0 KB | **Lines:** 49

**Declarations:**

---

## src\QuickClip\Recording\AutomaticRemuxAttempt.cs

**Language:** C# | **Size:** 2.0 KB | **Lines:** 57

**Declarations:**

---

## src\QuickClip\Recording\CameraOptions.cs

**Language:** C# | **Size:** 2.6 KB | **Lines:** 69

**Declarations:**

---

## src\QuickClip\Recording\CameraPlacement.cs

**Language:** C# | **Size:** 16.3 KB | **Lines:** 304

**Declarations:**

---

## src\QuickClip\Recording\CaptureEngine.AudioSignal.cs

**Language:** C# | **Size:** 5.1 KB | **Lines:** 108

**Imports:**
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Recording\CaptureEngine.Camera.cs

**Language:** C# | **Size:** 4.2 KB | **Lines:** 76

**Imports:**
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Recording\CaptureEngine.IsolatedAudioPlan.cs

**Language:** C# | **Size:** 3.1 KB | **Lines:** 71

**Imports:**
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Recording\CaptureEngine.VoiceTap.cs

**Language:** C# | **Size:** 1.6 KB | **Lines:** 33

**Imports:**
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Recording\CaptureEngine.cs

**Language:** C# | **Size:** 42.9 KB | **Lines:** 756

**Imports:**
- `System.Runtime.InteropServices`
- `Microsoft.Win32.SafeHandles`
- `QuickClip.Recording.Companion`

**Declarations:**

---

## src\QuickClip\Recording\CaptureRecoveryPolicy.cs

**Language:** C# | **Size:** 4.3 KB | **Lines:** 70

**Declarations:**

---

## src\QuickClip\Recording\CaptureSourcePolicy.cs

**Language:** C# | **Size:** 20.8 KB | **Lines:** 344

**Declarations:**

---

## src\QuickClip\Recording\Companion\ActivityClassifier.cs

**Language:** C# | **Size:** 2.6 KB | **Lines:** 73

**Declarations:**

---

## src\QuickClip\Recording\Companion\ActivityProbe.cs

**Language:** C# | **Size:** 12.9 KB | **Lines:** 237

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Text.RegularExpressions`

**Declarations:**

---

## src\QuickClip\Recording\Companion\CoreAudioInterfaces.cs

**Language:** C# | **Size:** 5.4 KB | **Lines:** 103

**Imports:**
- `System`

**Declarations:**

---

## src\QuickClip\Recording\Companion\DiscordCompositionOptions.cs

**Language:** C# | **Size:** 2.3 KB | **Lines:** 38

**Declarations:**

---

## src\QuickClip\Recording\Companion\DiscordDisplayAuthorization.cs

**Language:** C# | **Size:** 3.6 KB | **Lines:** 71

**Declarations:**

---

## src\QuickClip\Recording\Companion\DiscordGroupPolicy.cs

**Language:** C# | **Size:** 12.9 KB | **Lines:** 248

**Declarations:**

---

## src\QuickClip\Recording\DiscordConfiguration.cs

**Language:** C# | **Size:** 672 B | **Lines:** 20

**Imports:**
- `QuickClip.Recording.Companion`

**Declarations:**

---

## src\QuickClip\Recording\EndpointAudio.cs

**Language:** C# | **Size:** 6.3 KB | **Lines:** 115

**Declarations:**

---

## src\QuickClip\Recording\ForegroundGameHandoff.cs

**Language:** C# | **Size:** 1.5 KB | **Lines:** 45

**Declarations:**

---

## src\QuickClip\Recording\GameCaptureRouting.cs

**Language:** C# | **Size:** 15.6 KB | **Lines:** 252

**Imports:**
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\Recording\GameDetector.Passive.cs

**Language:** C# | **Size:** 6.1 KB | **Lines:** 116

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `QuickClip.Discovery`

**Declarations:**

---

## src\QuickClip\Recording\GameDetector.cs

**Language:** C# | **Size:** 18.5 KB | **Lines:** 350

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `Microsoft.Win32`
- `QuickClip.Discovery`

**Declarations:**

---

## src\QuickClip\Recording\ManualDesktopStatus.cs

**Language:** C# | **Size:** 8.9 KB | **Lines:** 133

**Declarations:**

---

## src\QuickClip\Recording\MicrophoneSampleWave.cs

**Language:** C# | **Size:** 1.5 KB | **Lines:** 29

**Imports:**
- `System.Buffers.Binary`

**Declarations:**

---

## src\QuickClip\Recording\MicrophoneSignal.cs

**Language:** C# | **Size:** 2.0 KB | **Lines:** 36

**Declarations:**

---

## src\QuickClip\Recording\Microphones.cs

**Language:** C# | **Size:** 3.0 KB | **Lines:** 53

**Imports:**
- `System.Text.RegularExpressions`

**Declarations:**

---

## src\QuickClip\Recording\Monitors.cs

**Language:** C# | **Size:** 12.6 KB | **Lines:** 240

**Imports:**
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Recording\Obs\ObsAutomaticAdmission.cs

**Language:** C# | **Size:** 3.8 KB | **Lines:** 63

**Declarations:**

---

## src\QuickClip\Recording\Obs\ObsGameTarget.cs

**Language:** C# | **Size:** 24.7 KB | **Lines:** 505

**Imports:**
- `System.Diagnostics`
- `System.Globalization`
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Recording\Obs\ObsHookEpoch.cs

**Language:** C# | **Size:** 6.2 KB | **Lines:** 98

**Declarations:**

---

## src\QuickClip\Recording\Obs\ObsHostProcess.cs

**Language:** C# | **Size:** 18.6 KB | **Lines:** 411

**Imports:**
- `System.Diagnostics`
- `System.Text`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\Obs\ObsNtBrokerLease.cs

**Language:** C# | **Size:** 12.4 KB | **Lines:** 262

**Imports:**
- `System.Buffers.Binary`
- `System.Runtime.InteropServices`
- `Microsoft.Win32.SafeHandles`

**Declarations:**

---

## src\QuickClip\Recording\Obs\ObsNtPinnedPayload.cs

**Language:** C# | **Size:** 3.2 KB | **Lines:** 67

**Imports:**
- `System.IO`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text`
- `Microsoft.Win32.SafeHandles`

**Declarations:**

---

## src\QuickClip\Recording\Obs\ObsStockModuleGate.cs

**Language:** C# | **Size:** 5.8 KB | **Lines:** 96

**Declarations:**

---

## src\QuickClip\Recording\Obs\ObsTargetOwner.cs

**Language:** C# | **Size:** 8.8 KB | **Lines:** 182

**Imports:**
- `System.Diagnostics`
- `System.Globalization`

**Declarations:**

---

## src\QuickClip\Recording\Obs\ObsTrialSession.cs

**Language:** C# | **Size:** 19.0 KB | **Lines:** 331

**Imports:**
- `System.Diagnostics`
- `Microsoft.Win32.SafeHandles`
- `System.Net`
- `System.Net.Sockets`
- `System.Text`

**Declarations:**

---

## src\QuickClip\Recording\PreferredCaptureAttempt.cs

**Language:** C# | **Size:** 20.5 KB | **Lines:** 382

**Imports:**
- `System.Diagnostics.CodeAnalysis`

**Declarations:**

---

## src\QuickClip\Recording\ProcessScan.cs

**Language:** C# | **Size:** 6.9 KB | **Lines:** 151

**Imports:**
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Recording\Recorder.AudioRouting.cs

**Language:** C# | **Size:** 4.6 KB | **Lines:** 103

**Declarations:**

---

## src\QuickClip\Recording\Recorder.Camera.cs

**Language:** C# | **Size:** 9.5 KB | **Lines:** 206

**Declarations:**

---

## src\QuickClip\Recording\Recorder.CameraSettings.cs

**Language:** C# | **Size:** 6.3 KB | **Lines:** 111

**Declarations:**

---

## src\QuickClip\Recording\Recorder.DesktopSettings.cs

**Language:** C# | **Size:** 4.1 KB | **Lines:** 88

**Declarations:**

---

## src\QuickClip\Recording\Recorder.Discord.cs

**Language:** C# | **Size:** 17.7 KB | **Lines:** 395

**Imports:**
- `System.Diagnostics`
- `QuickClip.Gallery`
- `QuickClip.Recording.Companion`

**Declarations:**

---

## src\QuickClip\Recording\Recorder.DiscordSettings.cs

**Language:** C# | **Size:** 5.6 KB | **Lines:** 116

**Imports:**
- `QuickClip.Recording.Companion`

**Declarations:**

---

## src\QuickClip\Recording\Recorder.DisplaySettings.cs

**Language:** C# | **Size:** 5.8 KB | **Lines:** 128

**Declarations:**

---

## src\QuickClip\Recording\Recorder.EncoderSettings.cs

**Language:** C# | **Size:** 9.7 KB | **Lines:** 170

**Imports:**
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\Recorder.OwnedFixture.cs

**Language:** C# | **Size:** 18.3 KB | **Lines:** 341

**Imports:**
- `System.Diagnostics`
- `System.Security.Cryptography`

**Declarations:**

---

## src\QuickClip\Recording\Recorder.Preview.cs

**Language:** C# | **Size:** 2.9 KB | **Lines:** 63

**Declarations:**

---

## src\QuickClip\Recording\Recorder.RecommendedQuality.cs

**Language:** C# | **Size:** 3.2 KB | **Lines:** 60

**Imports:**
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\Recorder.ServiceSettings.cs

**Language:** C# | **Size:** 13.4 KB | **Lines:** 270

**Declarations:**

---

## src\QuickClip\Recording\Recorder.SettingsMicrophoneCheck.cs

**Language:** C# | **Size:** 992 B | **Lines:** 23

**Declarations:**

---

## src\QuickClip\Recording\Recorder.Setup.cs

**Language:** C# | **Size:** 7.5 KB | **Lines:** 170

**Imports:**
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Views`

**Declarations:**

---

## src\QuickClip\Recording\Recorder.Utilities.cs

**Language:** C# | **Size:** 4.9 KB | **Lines:** 94

**Imports:**
- `QuickClip.Discovery`

**Declarations:**

---

## src\QuickClip\Recording\Recorder.cs

**Language:** C# | **Size:** 114.7 KB | **Lines:** 2018

**Imports:**
- `System.Collections.Immutable`
- `System.Diagnostics`
- `Microsoft.Win32`
- `QuickClip.Discovery`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\Recording\RecordingAudioMix.cs

**Language:** C# | **Size:** 3.0 KB | **Lines:** 60

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\RecordingLifecycle.cs

**Language:** C# | **Size:** 7.2 KB | **Lines:** 158

**Declarations:**

---

## src\QuickClip\Recording\RecordingPresets.cs

**Language:** C# | **Size:** 7.9 KB | **Lines:** 151

**Imports:**
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\RecordingPreview.cs

**Language:** C# | **Size:** 5.6 KB | **Lines:** 129

**Imports:**
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Recording\RecordingVideoOptions.cs

**Language:** C# | **Size:** 4.2 KB | **Lines:** 75

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\ReplayAdmissionOrder.cs

**Language:** C# | **Size:** 4.8 KB | **Lines:** 97

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\ReplayAutoConsolidation.cs

**Language:** C# | **Size:** 28.8 KB | **Lines:** 577

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `System.Diagnostics`

**Declarations:**

---

## src\QuickClip\Recording\ReplayMarkers.cs

**Language:** C# | **Size:** 11.6 KB | **Lines:** 245

**Declarations:**

---

## src\QuickClip\Recording\ReplayOriginalFormat.cs

**Language:** C# | **Size:** 453 B | **Lines:** 12

**Declarations:**

---

## src\QuickClip\Recording\ReplayOverlap.cs

**Language:** C# | **Size:** 5.7 KB | **Lines:** 117

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\ReplayOverlapService.cs

**Language:** C# | **Size:** 45.1 KB | **Lines:** 724

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\ReplaySegmentCatalog.FolderMoves.cs

**Language:** C# | **Size:** 7.0 KB | **Lines:** 121

**Imports:**
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\ReplaySegmentCatalog.Proofs.cs

**Language:** C# | **Size:** 2.5 KB | **Lines:** 51

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\Recording\ReplaySegmentCatalog.Remux.cs

**Language:** C# | **Size:** 1.4 KB | **Lines:** 43

**Imports:**
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\ReplaySegmentCatalog.Union.cs

**Language:** C# | **Size:** 10.8 KB | **Lines:** 194

**Imports:**
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\ReplaySegmentCatalog.cs

**Language:** C# | **Size:** 19.2 KB | **Lines:** 378

**Imports:**
- `Microsoft.Data.Sqlite`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\SettingsMicrophoneCheck.cs

**Language:** C# | **Size:** 7.8 KB | **Lines:** 196

**Imports:**
- `QuickClip.Recording.CaptureEngine`

**Declarations:**

---

## src\QuickClip\Recording\SharedReplayExporter.cs

**Language:** C# | **Size:** 11.7 KB | **Lines:** 200

**Imports:**
- `System.Globalization`
- `System.Text`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\SharedReplayManifest.cs

**Language:** C# | **Size:** 13.1 KB | **Lines:** 266

**Imports:**
- `System.Text`
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\SharedReplayMaterializer.cs

**Language:** C# | **Size:** 1.4 KB | **Lines:** 38

**Imports:**
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\SharedReplayPlayback.cs

**Language:** C# | **Size:** 639 B | **Lines:** 15

**Imports:**
- `QuickClip.Mpv`

**Declarations:**

---

## src\QuickClip\Recording\SharedReplaySourceProtection.cs

**Language:** C# | **Size:** 10.3 KB | **Lines:** 219

**Imports:**
- `System.Runtime.InteropServices`
- `System.Text`
- `Microsoft.Win32.SafeHandles`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\SharedReplayStore.cs

**Language:** C# | **Size:** 19.6 KB | **Lines:** 355

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\SharedTimelinePlanner.cs

**Language:** C# | **Size:** 3.4 KB | **Lines:** 83

**Declarations:**

---

## src\QuickClip\Recording\StandardReplayPublication.cs

**Language:** C# | **Size:** 18.8 KB | **Lines:** 358

**Imports:**
- `System.Buffers.Binary`
- `System.Globalization`
- `System.Diagnostics`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Recording\UtilityRecordingPolicy.cs

**Language:** C# | **Size:** 7.6 KB | **Lines:** 154

**Imports:**
- `System.Text.Json`
- `System.Text.Json.Serialization`
- `QuickClip.Discovery`

**Declarations:**

---

## src\QuickClip\Recording\VideoBenchmark.cs

**Language:** C# | **Size:** 5.1 KB | **Lines:** 91

**Imports:**
- `System.Diagnostics`
- `System.Text.Json`

**Declarations:**

---

## src\QuickClip\Recording\Voice\PhraseMatcher.cs

**Language:** C# | **Size:** 3.6 KB | **Lines:** 94

**Declarations:**

---

## src\QuickClip\Recording\Voice\Resampler48To16.cs

**Language:** C# | **Size:** 1.8 KB | **Lines:** 50

**Declarations:**

---

## src\QuickClip\Recording\Voice\SpeechModels.cs

**Language:** C# | **Size:** 8.4 KB | **Lines:** 192

**Imports:**
- `System.Security.Cryptography`
- `Microsoft.ML.OnnxRuntime`

**Declarations:**

---

## src\QuickClip\Recording\Voice\VoiceClipSettings.cs

**Language:** C# | **Size:** 3.4 KB | **Lines:** 73

**Imports:**
- `System.Text.Json`
- `System.Text.Json.Serialization`

**Declarations:**

---

## src\QuickClip\Recording\Voice\VoiceClipping.cs

**Language:** C# | **Size:** 11.3 KB | **Lines:** 323

**Declarations:**

---

## src\QuickClip\Recording\Voice\VoiceModelLocation.cs

**Language:** C# | **Size:** 1.9 KB | **Lines:** 44

**Declarations:**

---

## src\QuickClip\Recording\Voice\VoicePhrase.cs

**Language:** C# | **Size:** 8.5 KB | **Lines:** 179

**Declarations:**

---

## src\QuickClip\Recording\Voice\VoicePhraseProfile.cs

**Language:** C# | **Size:** 7.7 KB | **Lines:** 167

**Imports:**
- `System.Security.Cryptography`

**Declarations:**

---

## src\QuickClip\Recording\Voice\VoiceRouting.cs

**Language:** C# | **Size:** 853 B | **Lines:** 16

**Declarations:**

---

## src\QuickClip\Recording\Voice\VoiceSegmenter.cs

**Language:** C# | **Size:** 6.8 KB | **Lines:** 158

**Declarations:**

---

## src\QuickClip\Recording\Voice\VoiceThresholds.cs

**Language:** C# | **Size:** 1.5 KB | **Lines:** 33

**Declarations:**

---

## src\QuickClip\Recording\Voice\VoiceTrigger.cs

**Language:** C# | **Size:** 21.1 KB | **Lines:** 554

**Declarations:**

---

## src\QuickClip\Recording\Voice\WavFile.cs

**Language:** C# | **Size:** 2.8 KB | **Lines:** 75

**Declarations:**

---

## src\QuickClip\Recording\Voice\Wsola.cs

**Language:** C# | **Size:** 2.5 KB | **Lines:** 64

**Declarations:**

---

## src\QuickClip\SharingProfiles.cs

**Language:** C# | **Size:** 9.2 KB | **Lines:** 178

**Imports:**
- `System.Globalization`
- `System.Text.Json`
- `System.Text.Json.Serialization`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Shell\AppHost.cs

**Language:** C# | **Size:** 73.4 KB | **Lines:** 1461

**Imports:**
- `System.Runtime.InteropServices`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Interop`
- `System.Windows.Threading`
- `QuickClip.Discovery`
- `QuickClip.Recording`
- `QuickClip.Updates`
- `QuickClip.Views`

**Declarations:**

---

## src\QuickClip\Shell\AppVolume.cs

**Language:** C# | **Size:** 7.2 KB | **Lines:** 203

**Imports:**
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Shell\BackgroundActivity.cs

**Language:** C# | **Size:** 2.1 KB | **Lines:** 58

**Declarations:**

---

## src\QuickClip\Shell\CaptureAlertPolicy.cs

**Language:** C# | **Size:** 2.3 KB | **Lines:** 61

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Shell\CaptureHealthSignal.cs

**Language:** C# | **Size:** 4.3 KB | **Lines:** 109

**Declarations:**

---

## src\QuickClip\Shell\ClipFeedback.cs

**Language:** C# | **Size:** 11.4 KB | **Lines:** 217

**Imports:**
- `System.Globalization`
- `System.Windows`

**Declarations:**

---

## src\QuickClip\Shell\ClipNotificationOverlay.cs

**Language:** C# | **Size:** 32.6 KB | **Lines:** 632

**Imports:**
- `System.Runtime.InteropServices`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Interop`
- `System.Windows.Media`
- `System.Windows.Media.Animation`
- `System.Windows.Shapes`
- `System.Windows.Threading`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Shell\ClipOverlayImage.cs

**Language:** C# | **Size:** 10.2 KB | **Lines:** 194

**Imports:**
- `System.IO`
- `System.Windows.Media.Imaging`

**Declarations:**

---

## src\QuickClip\Shell\ClipSound.cs

**Language:** C# | **Size:** 1.8 KB | **Lines:** 41

**Imports:**
- `System.Reflection`
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Shell\ClipSoundCustom.cs

**Language:** C# | **Size:** 6.3 KB | **Lines:** 129

**Imports:**
- `System.Buffers.Binary`
- `System.ComponentModel`
- `System.Diagnostics`
- `System.IO`

**Declarations:**

---

## src\QuickClip\Shell\ClipSoundOutput.cs

**Language:** C# | **Size:** 10.0 KB | **Lines:** 220

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Shell\CoreAudio.cs

**Language:** C# | **Size:** 7.4 KB | **Lines:** 148

**Imports:**
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Shell\ExternalPlayer.cs

**Language:** C# | **Size:** 2.9 KB | **Lines:** 64

**Imports:**
- `System.Diagnostics`

**Declarations:**

---

## src\QuickClip\Shell\FeedbackVisuals.cs

**Language:** C# | **Size:** 28.9 KB | **Lines:** 512

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Documents`
- `System.Windows.Media`
- `System.Windows.Media.Animation`
- `System.Windows.Media.Effects`
- `System.Windows.Shapes`

**Declarations:**

---

## src\QuickClip\Shell\Hotkey.cs

**Language:** C# | **Size:** 2.3 KB | **Lines:** 60

**Imports:**
- `System.Windows.Input`

**Declarations:**

---

## src\QuickClip\Shell\MicrophoneIndicatorSignal.cs

**Language:** C# | **Size:** 3.6 KB | **Lines:** 77

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Recording.CaptureEngine`

**Declarations:**

---

## src\QuickClip\Shell\RecordingHotkeys.cs

**Language:** C# | **Size:** 6.5 KB | **Lines:** 119

**Declarations:**

---

## src\QuickClip\Shell\RecordingHudView.cs

**Language:** C# | **Size:** 7.4 KB | **Lines:** 168

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Media.Animation`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Shell\RecordingIndicator.cs

**Language:** C# | **Size:** 12.1 KB | **Lines:** 285

**Imports:**
- `System.Windows.Threading`
- `Microsoft.Win32`
- `QuickClip.Recording`
- `QuickClip.Recording.CaptureEngine`

**Declarations:**

---

## src\QuickClip\Shell\RecordingStartupPreferences.cs

**Language:** C# | **Size:** 2.9 KB | **Lines:** 55

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Shell\RecordingStatusIcon.cs

**Language:** C# | **Size:** 8.9 KB | **Lines:** 184

**Imports:**
- `System.Runtime.InteropServices`
- `System.Windows`
- `System.Windows.Interop`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Shell\ShellClipboard.cs

**Language:** C# | **Size:** 5.0 KB | **Lines:** 106

**Imports:**
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Shell\ShellIntegration.cs

**Language:** C# | **Size:** 9.0 KB | **Lines:** 196

**Imports:**
- `System.Runtime.InteropServices`
- `Microsoft.Win32`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Shell\ShellRecycle.cs

**Language:** C# | **Size:** 5.9 KB | **Lines:** 99

**Imports:**
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Shell\Startup.cs

**Language:** C# | **Size:** 6.7 KB | **Lines:** 165

**Imports:**
- `System.IO.Pipes`
- `System.Text`
- `Microsoft.Win32`

**Declarations:**

---

## src\QuickClip\Shell\WebmOverlayAnimation.cs

**Language:** C# | **Size:** 6.5 KB | **Lines:** 143

**Imports:**
- `System.ComponentModel`
- `System.Diagnostics`
- `System.Globalization`
- `System.IO`
- `System.Text.Json`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Themes\ThemeDocument.cs

**Language:** C# | **Size:** 18.6 KB | **Lines:** 351

**Imports:**
- `System.Collections.Frozen`
- `System.Collections.Immutable`
- `System.Text.Json`
- `System.Windows.Media`

**Declarations:**

---

## src\QuickClip\Themes\ThemeGradient.cs

**Language:** C# | **Size:** 6.1 KB | **Lines:** 119

**Imports:**
- `System.Collections.Immutable`
- `System.Windows`
- `System.Windows.Media`

**Declarations:**

---

## src\QuickClip\Themes\ThemePalette.cs

**Language:** C# | **Size:** 4.2 KB | **Lines:** 88

**Imports:**
- `System.Globalization`
- `System.Windows.Media`

**Declarations:**

---

## src\QuickClip\Themes\ThemeReadability.cs

**Language:** C# | **Size:** 4.1 KB | **Lines:** 95

**Imports:**
- `System.Collections.Immutable`
- `System.Windows.Media`

**Declarations:**

---

## src\QuickClip\Themes\ThemeResources.cs

**Language:** C# | **Size:** 12.3 KB | **Lines:** 215

**Imports:**
- `System.ComponentModel`
- `System.Text`
- `System.Windows`
- `System.Windows.Media`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\Updates\AppVersion.cs

**Language:** C# | **Size:** 3.1 KB | **Lines:** 71

**Imports:**
- `System.Reflection`

**Declarations:**

---

## src\QuickClip\Updates\LegacyMigrationBridgePreflight.cs

**Language:** C# | **Size:** 8.3 KB | **Lines:** 137

**Imports:**
- `System.Diagnostics`
- `System.Security.Cryptography`
- `System.Text.RegularExpressions`

**Declarations:**

---

## src\QuickClip\Updates\LibraryContentProof.cs

**Language:** C# | **Size:** 5.5 KB | **Lines:** 124

**Imports:**
- `System.Buffers.Binary`
- `System.Security.Cryptography`
- `System.Text`
- `Microsoft.Data.Sqlite`

**Declarations:**

---

## src\QuickClip\Updates\MuninnReleaseFeed.cs

**Language:** C# | **Size:** 11.0 KB | **Lines:** 200

**Imports:**
- `System.Net`
- `System.Net.Http`
- `System.Net.Http.Headers`
- `System.Security.Cryptography`
- `System.Text`
- `System.Text.Json`

**Declarations:**

---

## src\QuickClip\Updates\PersonalInstaller.cs

**Language:** C# | **Size:** 14.7 KB | **Lines:** 289

**Imports:**
- `System.ComponentModel`
- `System.Diagnostics`
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\Updates\PersonalProfileMigration.cs

**Language:** C# | **Size:** 76.9 KB | **Lines:** 1317

**Imports:**
- `System.Collections.Immutable`
- `System.Reflection`
- `System.Runtime.InteropServices`
- `Microsoft.Win32.SafeHandles`
- `System.Security.Cryptography`
- `System.Text`
- `System.Text.Json`
- `System.Text.Json.Nodes`
- `System.Text.Json.Serialization`
- `System.Text.RegularExpressions`
- *... and 3 more imports*

**Declarations:**

---

## src\QuickClip\Updates\ReleaseNotes.cs

**Language:** C# | **Size:** 6.9 KB | **Lines:** 137

**Imports:**
- `System.Text.Json`
- `System.Text.RegularExpressions`

**Declarations:**

---

## src\QuickClip\Updates\Updater.cs

**Language:** C# | **Size:** 18.2 KB | **Lines:** 347

**Imports:**
- `System.Diagnostics`
- `System.IO.Compression`
- `System.Net.Http`
- `System.Security.Cryptography`
- `System.Text.Json`

**Declarations:**

---

## src\QuickClip\Util.cs

**Language:** C# | **Size:** 5.1 KB | **Lines:** 132

**Imports:**
- `System.Diagnostics`
- `System.Globalization`
- `System.Text`

**Declarations:**

---

## src\QuickClip\Views\AppearanceSettings.xaml.cs

**Language:** C# | **Size:** 9.1 KB | **Lines:** 195

**Imports:**
- `System.Collections.ObjectModel`
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Themes`

**Declarations:**

---

## src\QuickClip\Views\ClipDeleteDialog.xaml.cs

**Language:** C# | **Size:** 644 B | **Lines:** 15

**Imports:**
- `System.Windows`

**Declarations:**

---

## src\QuickClip\Views\ClipDetailsEditor.xaml.cs

**Language:** C# | **Size:** 23.0 KB | **Lines:** 561

**Imports:**
- `System.Diagnostics`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Threading`
- `QuickClip.Gallery`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\Views\CustomThemeEditor.xaml.cs

**Language:** C# | **Size:** 18.6 KB | **Lines:** 424

**Imports:**
- `System.ComponentModel`
- `System.Globalization`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`
- `QuickClip.NativeUi`
- `System.Windows.Media`
- `Microsoft.Win32`
- `QuickClip.Themes`

**Declarations:**

---

## src\QuickClip\Views\DiagnosticsView.xaml.cs

**Language:** C# | **Size:** 4.8 KB | **Lines:** 134

**Imports:**
- `System.Runtime.InteropServices`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Threading`
- `Microsoft.Win32`

**Declarations:**

---

## src\QuickClip\Views\EditorSource.cs

**Language:** C# | **Size:** 3.9 KB | **Lines:** 78

**Imports:**
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\Views\EditorTrimPlayback.cs

**Language:** C# | **Size:** 2.0 KB | **Lines:** 49

**Imports:**
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Views\EditorView.Draft.cs

**Language:** C# | **Size:** 18.4 KB | **Lines:** 436

**Imports:**
- `System.Windows`
- `System.Windows.Threading`
- `QuickClip.Controls`
- `QuickClip.Gallery`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\Views\EditorView.ExternalPlayer.cs

**Language:** C# | **Size:** 2.5 KB | **Lines:** 60

**Imports:**
- `System.Diagnostics`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\Views\EditorView.Fullscreen.cs

**Language:** C# | **Size:** 6.6 KB | **Lines:** 148

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `QuickClip.Controls`

**Declarations:**

---

## src\QuickClip\Views\EditorView.MediaJobs.cs

**Language:** C# | **Size:** 10.7 KB | **Lines:** 191

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `QuickClip.Gallery`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Views\EditorView.Source.cs

**Language:** C# | **Size:** 25.7 KB | **Lines:** 599

**Imports:**
- `System.Windows`
- `System.Windows.Threading`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Views\EditorView.xaml.cs

**Language:** C# | **Size:** 127.9 KB | **Lines:** 2738

**Imports:**
- `System.Collections.ObjectModel`
- `System.ComponentModel`
- `System.Diagnostics`
- `System.Globalization`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Documents`
- `System.Windows.Controls.Primitives`
- *... and 9 more imports*

**Declarations:**

---

## src\QuickClip\Views\ExternalPlayerDialogs.cs

**Language:** C# | **Size:** 3.0 KB | **Lines:** 74

**Imports:**
- `System.ComponentModel`
- `System.Diagnostics`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `Microsoft.Win32`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\Views\GalleryHoverPreview.cs

**Language:** C# | **Size:** 7.4 KB | **Lines:** 192

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Threading`
- `QuickClip.Library`
- `QuickClip.Gallery`
- `QuickClip.Controls`
- `QuickClip.Mpv`

**Declarations:**

---

## src\QuickClip\Views\GalleryView.Collections.cs

**Language:** C# | **Size:** 27.5 KB | **Lines:** 411

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Automation`
- `QuickClip.Discovery`
- `QuickClip.Gallery`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\Views\GalleryView.Edits.cs

**Language:** C# | **Size:** 6.7 KB | **Lines:** 172

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `QuickClip.Gallery`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\Views\GalleryView.GameHub.cs

**Language:** C# | **Size:** 760 B | **Lines:** 19

**Imports:**
- `System.Windows`
- `QuickClip.Gallery`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\Views\GalleryView.Overlaps.cs

**Language:** C# | **Size:** 7.1 KB | **Lines:** 152

**Imports:**
- `System.Windows`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Views\GalleryView.SmoothScroll.cs

**Language:** C# | **Size:** 4.5 KB | **Lines:** 111

**Imports:**
- `System.Diagnostics`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Media`

**Declarations:**

---

## src\QuickClip\Views\GalleryView.Tags.cs

**Language:** C# | **Size:** 21.3 KB | **Lines:** 372

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `QuickClip.Gallery`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\Views\GalleryView.Zoom.cs

**Language:** C# | **Size:** 8.9 KB | **Lines:** 208

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Threading`
- `QuickClip.Gallery`

**Declarations:**

---

## src\QuickClip\Views\GalleryView.xaml.cs

**Language:** C# | **Size:** 87.1 KB | **Lines:** 1825

**Imports:**
- `System.Diagnostics`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Threading`
- `Microsoft.Win32`
- `QuickClip.Gallery`
- `QuickClip.Library`
- *... and 2 more imports*

**Declarations:**

---

## src\QuickClip\Views\GamesSettingsView.Collections.cs

**Language:** C# | **Size:** 10.1 KB | **Lines:** 157

**Imports:**
- `System.Collections.Immutable`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `QuickClip.Discovery`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\Views\GamesSettingsView.Row.cs

**Language:** C# | **Size:** 13.7 KB | **Lines:** 241

**Imports:**
- `System.Collections.Immutable`
- `System.ComponentModel`
- `QuickClip.Discovery`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Views\GamesSettingsView.xaml.cs

**Language:** C# | **Size:** 59.2 KB | **Lines:** 1135

**Imports:**
- `System.Collections.Immutable`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Data`
- `System.Windows.Media`
- `Microsoft.Win32`
- `QuickClip.Discovery`
- `QuickClip.Recording`
- `QuickClip.Recording.Companion`

**Declarations:**

---

## src\QuickClip\Views\LibraryInventory.cs

**Language:** C# | **Size:** 3.3 KB | **Lines:** 66

**Declarations:**

---

## src\QuickClip\Views\ModalDialog.cs

**Language:** C# | **Size:** 10.2 KB | **Lines:** 188

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Interop`
- `System.Windows.Media`
- `System.Windows.Threading`

**Declarations:**

---

## src\QuickClip\Views\PlayerView.xaml.cs

**Language:** C# | **Size:** 25.0 KB | **Lines:** 627

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Threading`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Mpv`
- *... and 2 more imports*

**Declarations:**

---

## src\QuickClip\Views\ProjectView.xaml.cs

**Language:** C# | **Size:** 29.7 KB | **Lines:** 700

**Imports:**
- `System.Collections.ObjectModel`
- `System.ComponentModel`
- `System.Diagnostics`
- `System.Runtime.CompilerServices`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Threading`
- *... and 6 more imports*

**Declarations:**

---

## src\QuickClip\Views\RecordingDimensions.cs

**Language:** C# | **Size:** 2.9 KB | **Lines:** 66

**Imports:**
- `System.Globalization`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Views\ReplayOverlapWindow.xaml.cs

**Language:** C# | **Size:** 6.0 KB | **Lines:** 135

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Threading`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.Camera.cs

**Language:** C# | **Size:** 12.9 KB | **Lines:** 298

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.ClipFeedback.cs

**Language:** C# | **Size:** 24.7 KB | **Lines:** 421

**Imports:**
- `System.Globalization`
- `System.IO`
- `System.Windows`
- `Microsoft.Win32`
- `System.Windows.Controls`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.Discord.cs

**Language:** C# | **Size:** 18.2 KB | **Lines:** 370

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `Microsoft.Win32`
- `QuickClip.Recording`
- `QuickClip.Recording.Companion`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.Displays.cs

**Language:** C# | **Size:** 17.9 KB | **Lines:** 373

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.EndpointAudio.cs

**Language:** C# | **Size:** 27.7 KB | **Lines:** 528

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Input`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.Experience.cs

**Language:** C# | **Size:** 27.8 KB | **Lines:** 527

**Imports:**
- `System.IO`
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Gallery`
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.ExternalPlayer.cs

**Language:** C# | **Size:** 425 B | **Lines:** 14

**Imports:**
- `System.Windows`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.GameProfiles.cs

**Language:** C# | **Size:** 14.3 KB | **Lines:** 269

**Imports:**
- `System.Globalization`
- `System.Text.Json`
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Discovery`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.Hotkeys.cs

**Language:** C# | **Size:** 6.6 KB | **Lines:** 142

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Input`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.Interface.cs

**Language:** C# | **Size:** 3.7 KB | **Lines:** 95

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.Library.cs

**Language:** C# | **Size:** 9.6 KB | **Lines:** 192

**Imports:**
- `System.Diagnostics`
- `System.Windows`
- `Microsoft.Win32`
- `QuickClip.Gallery`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.MicrophoneSignal.cs

**Language:** C# | **Size:** 13.6 KB | **Lines:** 290

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Threading`
- `QuickClip.Recording`
- `QuickClip.Shell`
- `QuickClip.Recording.CaptureEngine`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.RecordingDimensions.cs

**Language:** C# | **Size:** 13.1 KB | **Lines:** 278

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.ReplayOverlap.cs

**Language:** C# | **Size:** 1.9 KB | **Lines:** 48

**Imports:**
- `System.Windows`
- `System.Windows.Controls`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.Startup.cs

**Language:** C# | **Size:** 2.2 KB | **Lines:** 54

**Imports:**
- `System.Windows`
- `QuickClip.Shell`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.Updates.cs

**Language:** C# | **Size:** 2.7 KB | **Lines:** 45

**Imports:**
- `System.Diagnostics`
- `System.Windows`
- `QuickClip.Updates`

**Declarations:**

---

## src\QuickClip\Views\SettingsView.xaml.cs

**Language:** C# | **Size:** 52.3 KB | **Lines:** 1000

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Threading`
- `Microsoft.Win32`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Shell`
- `QuickClip.Updates`

**Declarations:**

---

## src\QuickClip\Views\SharingDialogs.cs

**Language:** C# | **Size:** 6.9 KB | **Lines:** 142

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`

**Declarations:**

---

## src\QuickClip\Views\StorageDashboard.xaml.cs

**Language:** C# | **Size:** 3.6 KB | **Lines:** 91

**Imports:**
- `System.Diagnostics`
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Gallery`

**Declarations:**

---

## src\QuickClip\Views\TextPrompt.xaml.cs

**Language:** C# | **Size:** 285 B | **Lines:** 9

**Imports:**
- `System.Windows`

**Declarations:**

---

## src\QuickClip\Views\WhatsNewView.xaml.cs

**Language:** C# | **Size:** 4.2 KB | **Lines:** 97

**Imports:**
- `System.Diagnostics`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Documents`
- `System.Windows.Media`
- `QuickClip.Updates`

**Declarations:**

---

## src\QuickClip\Web\AppSnapshotService.cs

**Language:** C# | **Size:** 6.8 KB | **Lines:** 141

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Web\BridgeDispatcher.cs

**Language:** C# | **Size:** 9.4 KB | **Lines:** 256

**Imports:**
- `System.Text.Json`

**Declarations:**

---

## src\QuickClip\Web\BridgeProtocol.cs

**Language:** C# | **Size:** 11.3 KB | **Lines:** 261

**Imports:**
- `System.Text`
- `System.Text.Json`
- `System.Text.Json.Serialization`

**Declarations:**

---

## src\QuickClip\Web\LibraryPageService.cs

**Language:** C# | **Size:** 54.8 KB | **Lines:** 983

**Imports:**
- `System.Security.Cryptography`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Web\NativeDiskOrganization.cs

**Language:** C# | **Size:** 9.8 KB | **Lines:** 172

**Imports:**
- `System.Security.Cryptography`
- `System.Text`
- `QuickClip.Gallery`
- `QuickClip.Library`

**Declarations:**

---

## src\QuickClip\Web\NativeSurfaceHost.cs

**Language:** C# | **Size:** 11.2 KB | **Lines:** 213

**Imports:**
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip\Web\NativeSurfaceLayout.cs

**Language:** C# | **Size:** 7.5 KB | **Lines:** 144

**Declarations:**

---

## src\QuickClip\Web\PlaybackAudioPlan.cs

**Language:** C# | **Size:** 9.0 KB | **Lines:** 154

**Imports:**
- `QuickClip.Media`
- `QuickClip.Mpv`
- `System.Globalization`

**Declarations:**

---

## src\QuickClip\Web\PlaybackContract.cs

**Language:** C# | **Size:** 8.7 KB | **Lines:** 168

**Imports:**
- `System.Text.Json`

**Declarations:**

---

## src\QuickClip\Web\PlaybackController.cs

**Language:** C# | **Size:** 52.2 KB | **Lines:** 1081

**Imports:**
- `System.Globalization`
- `QuickClip.Mpv`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Web\ThumbnailFlights.cs

**Language:** C# | **Size:** 4.4 KB | **Lines:** 130

**Declarations:**

---

## src\QuickClip\Web\WebBridgeSession.cs

**Language:** C# | **Size:** 13.3 KB | **Lines:** 276

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Web\WebEditDraftService.cs

**Language:** C# | **Size:** 8.6 KB | **Lines:** 122

**Imports:**
- `QuickClip.Library`
- `QuickClip.Media`
- `System.Security.Cryptography`
- `System.Text`
- `System.Text.Json`

**Declarations:**

---

## src\QuickClip\Web\WebEditorService.cs

**Language:** C# | **Size:** 34.0 KB | **Lines:** 530

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `System.Text.Json`

**Declarations:**

---

## src\QuickClip\Web\WebHostLifecycle.cs

**Language:** C# | **Size:** 4.0 KB | **Lines:** 118

**Declarations:**

---

## src\QuickClip\Web\WebHostWindow.cs

**Language:** C# | **Size:** 31.6 KB | **Lines:** 619

**Imports:**
- `System.Runtime.InteropServices`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Interop`
- `System.Windows.Media`
- `System.Windows.Shell`
- `Microsoft.Web.WebView2.Core`

**Declarations:**

---

## src\QuickClip\Web\WebLibraryAnnotations.cs

**Language:** C# | **Size:** 7.3 KB | **Lines:** 117

**Imports:**
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## src\QuickClip\Web\WebLibraryImport.cs

**Language:** C# | **Size:** 9.0 KB | **Lines:** 141

**Imports:**
- `System.Security.Cryptography`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Web\WebSettingsService.cs

**Language:** C# | **Size:** 3.2 KB | **Lines:** 62

**Imports:**
- `System.Text.Json`
- `QuickClip.Recording`

**Declarations:**

---

## src\QuickClip\Web\WebThumbnailRoute.cs

**Language:** C# | **Size:** 2.2 KB | **Lines:** 42

**Declarations:**

---

## src\QuickClip.Capture\Api.cpp

**Language:** C++ | **Size:** 74.7 KB | **Lines:** 1613

**Imports:**
- `"Engine.h"`
- `"ObsTransportLease.h"`
- `"CameraCapture.h"`
- `"CameraOverlay.h"`
- `"GroupCapture.h"`
- `"DiscordPlaceholder.h"`
- `<objbase.h>`
- `<algorithm>`
- `<cmath>`
- `<future>`
- *... and 1 more imports*

**Declarations:**

---

## src\QuickClip.Capture\Audio.cpp

**Language:** C++ | **Size:** 60.1 KB | **Lines:** 1335

**Imports:**
- `"Audio.h"`
- `"Engine.h"`
- `<audioclient.h>`
- `<audioclientactivationparams.h>`
- `<avrt.h>`
- `<endpointvolume.h>`
- `<mmdeviceapi.h>`
- `<wrl/client.h>`
- `<wrl/implements.h>`
- `<algorithm>`
- *... and 9 more imports*

**Declarations:**

---

## src\QuickClip.Capture\Audio.h

**Language:** C | **Size:** 18.1 KB | **Lines:** 409

**Imports:**
- `"Common.h"`
- `<array>`
- `<atomic>`
- `<deque>`
- `<map>`
- `<memory>`
- `<mutex>`
- `<optional>`
- `<set>`
- `<thread>`
- *... and 1 more imports*

**Declarations:**

---

## src\QuickClip.Capture\CameraCapture.cpp

**Language:** C++ | **Size:** 37.5 KB | **Lines:** 773

**Imports:**
- `"CameraCapture.h"`
- `<mfapi.h>`
- `<mferror.h>`
- `<mfidl.h>`
- `<mfreadwrite.h>`
- `<wrl/client.h>`
- `<algorithm>`
- `<chrono>`
- `<cmath>`
- `<cstring>`
- *... and 3 more imports*

**Declarations:**

---

## src\QuickClip.Capture\CameraCapture.h

**Language:** C | **Size:** 2.4 KB | **Lines:** 69

**Imports:**
- `"Common.h"`
- `<condition_variable>`
- `<functional>`
- `<memory>`
- `<mutex>`
- `<thread>`
- `<vector>`

**Declarations:**

---

## src\QuickClip.Capture\CameraOverlay.cpp

**Language:** C++ | **Size:** 19.5 KB | **Lines:** 402

**Imports:**
- `"CameraOverlay.h"`
- `<d3dcompiler.h>`
- `<algorithm>`
- `<array>`
- `<cmath>`
- `<limits>`
- `Microsoft::WRL::ComPtr`

**Declarations:**

---

## src\QuickClip.Capture\CameraOverlay.h

**Language:** C | **Size:** 1.8 KB | **Lines:** 46

**Imports:**
- `"CameraCapture.h"`
- `<d3d11_1.h>`
- `<wrl/client.h>`

**Declarations:**

---

## src\QuickClip.Capture\Common.h

**Language:** C | **Size:** 1.8 KB | **Lines:** 52

**Imports:**
- `<windows.h>`
- `<cstdint>`
- `<string>`

**Declarations:**

---

## src\QuickClip.Capture\DiscordDwmHost.cpp

**Language:** C++ | **Size:** 9.7 KB | **Lines:** 206

**Imports:**
- `"DiscordDwmHost.h"`
- `"DiscordLayout.h"`
- `<algorithm>`
- `<cmath>`
- `<stdexcept>`

**Declarations:**

---

## src\QuickClip.Capture\DiscordDwmHost.h

**Language:** C | **Size:** 1.6 KB | **Lines:** 42

**Imports:**
- `"QcGameWindow.h"`
- `<windows.h>`
- `<dwmapi.h>`
- `<string>`

**Declarations:**

---

## src\QuickClip.Capture\DiscordLayout.h

**Language:** C | **Size:** 7.3 KB | **Lines:** 155

**Imports:**
- `<algorithm>`
- `<array>`
- `<cstdint>`

**Declarations:**

---

## src\QuickClip.Capture\DiscordPlaceholder.cpp

**Language:** C++ | **Size:** 4.4 KB | **Lines:** 79

**Imports:**
- `"DiscordPlaceholder.h"`
- `"DiscordLayout.h"`
- `<windows.h>`
- `<wincodec.h>`
- `<wrl/client.h>`
- `<iterator>`
- `<new>`
- `<utility>`

**Declarations:**

---

## src\QuickClip.Capture\DiscordPlaceholder.h

**Language:** C | **Size:** 274 B | **Lines:** 13

**Imports:**
- `<cstdint>`
- `<string>`
- `<vector>`

**Declarations:**

---

## src\QuickClip.Capture\DiscordSource.cpp

**Language:** C++ | **Size:** 8.0 KB | **Lines:** 187

**Imports:**
- `"DiscordSource.h"`
- `<dwmapi.h>`
- `<shlobj.h>`
- `<softpub.h>`
- `<wintrust.h>`
- `<algorithm>`
- `<cwchar>`
- `<string_view>`

**Declarations:**

---

## src\QuickClip.Capture\DiscordSource.h

**Language:** C | **Size:** 2.3 KB | **Lines:** 64

**Imports:**
- `"DiscordLayout.h"`
- `"QcGameWindow.h"`
- `<string>`
- `<vector>`

**Declarations:**

---

## src\QuickClip.Capture\Engine.cpp

**Language:** C++ | **Size:** 181.9 KB | **Lines:** 3447

**Imports:**
- `"GroupCapture.h"`
- `"Engine.h"`
- `"ObsTransportLease.h"`
- `"ObsConsumerPacing.h"`
- `"ObsContentSampler.h"`
- `"GpuScale.h"`
- `"RecordingPreviewTap.h"`
- `"CameraOverlay.h"`
- `"ReplayUnion.h"`
- `<dxgi1_2.h>`
- *... and 11 more imports*

**Declarations:**

---

## src\QuickClip.Capture\Engine.h

**Language:** C | **Size:** 15.2 KB | **Lines:** 343

**Imports:**
- `<array>`
- `"Audio.h"`
- `"ObsContentSnapshot.h"`
- `"QcGameWindow.h"`
- `"DiscordSource.h"`
- `"VoiceTap.h"`
- `<deque>`
- `<map>`
- `<memory>`
- `<shared_mutex>`

**Declarations:**

---

## src\QuickClip.Capture\GpuScale.cpp

**Language:** C++ | **Size:** 6.0 KB | **Lines:** 107

**Imports:**
- `"GpuScale.h"`

**Declarations:**

---

## src\QuickClip.Capture\GpuScale.h

**Language:** C | **Size:** 1.2 KB | **Lines:** 32

**Imports:**
- `"Engine.h"`
- `<d3d11.h>`
- `<wrl/client.h>`

**Declarations:**

---

## src\QuickClip.Capture\GroupCapture.cpp

**Language:** C++ | **Size:** 34.6 KB | **Lines:** 705

**Imports:**
- `"GroupCapture.h"`
- `"DiscordDwmHost.h"`
- `"DiscordPlaceholder.h"`
- `"CameraOverlay.h"`
- `"ObsContentSampler.h"`
- `<d3d11_4.h>`
- `<d3dcompiler.h>`
- `<dwmapi.h>`
- `<dxgi1_4.h>`
- `<wrl/client.h>`
- *... and 14 more imports*

**Declarations:**

---

## src\QuickClip.Capture\GroupCapture.h

**Language:** C | **Size:** 2.4 KB | **Lines:** 53

**Imports:**
- `"DiscordSource.h"`
- `"CameraCapture.h"`
- `<string>`
- `<vector>`
- `<memory>`

**Declarations:**

---

## src\QuickClip.Capture\IsolatedAudioPlan.cpp

**Language:** C++ | **Size:** 9.0 KB | **Lines:** 180

**Imports:**
- `"IsolatedAudioPlan.h"`
- `"Engine.h"`
- `<cstring>`

**Declarations:**

---

## src\QuickClip.Capture\IsolatedAudioPlan.h

**Language:** C | **Size:** 4.9 KB | **Lines:** 121

**Imports:**
- `"Audio.h"`
- `<cstddef>`

**Declarations:**

---

## src\QuickClip.Capture\ObsConsumerPacing.h

**Language:** C | **Size:** 2.6 KB | **Lines:** 52

**Imports:**
- `<cstdint>`
- `<cstdio>`
- `<string>`

**Declarations:**

---

## src\QuickClip.Capture\ObsContentHealth.h

**Language:** C | **Size:** 2.8 KB | **Lines:** 58

**Imports:**
- `<cstdint>`
- `<cstdio>`
- `<string>`

**Declarations:**

---

## src\QuickClip.Capture\ObsContentSampler.h

**Language:** C | **Size:** 4.3 KB | **Lines:** 87

**Imports:**
- `"ObsContentHealth.h"`
- `<d3d11.h>`
- `<wrl/client.h>`
- `<array>`

**Declarations:**

---

## src\QuickClip.Capture\ObsContentSnapshot.h

**Language:** C | **Size:** 2.5 KB | **Lines:** 57

**Imports:**
- `"ObsContentHealth.h"`
- `<cstdint>`

**Declarations:**

---

## src\QuickClip.Capture\ObsDisplayAuthority.h

**Language:** C | **Size:** 8.4 KB | **Lines:** 182

**Imports:**
- `<windows.h>`
- `<cstdint>`
- `<cwchar>`
- `<mutex>`
- `<string>`
- `<utility>`
- `<vector>`

**Declarations:**

`static constexpr uint64_t FreshnessMs = 1000`

`static constexpr uint64_t TransientGraceMs = 10000`

---

## src\QuickClip.Capture\ObsTransportLease.h

**Language:** C | **Size:** 12.7 KB | **Lines:** 275

**Imports:**
- `"QcGameWindow.h"`
- `"ObsDisplayAuthority.h"`
- `<d3d11_1.h>`
- `<dxgi1_2.h>`
- `<wrl/client.h>`
- `<atomic>`
- `<cstddef>`
- `<string>`
- `<vector>`

**Declarations:**

`static bool RetainProcess(Handle& handle, HANDLE input, DWORD pid, uint64_t stamp) noexcept`

`static bool Fresh(uint64_t captured, uint64_t now) noexcept`

---

## src\QuickClip.Capture\QcGameWindow.h

**Language:** C | **Size:** 308 B | **Lines:** 14

**Imports:**
- `<windows.h>`
- `<stdint.h>`

---

## src\QuickClip.Capture\RecordingPreviewTap.h

**Language:** C | **Size:** 17.0 KB | **Lines:** 323

**Imports:**
- `"Engine.h"`
- `<d3d11.h>`
- `<wrl/client.h>`
- `<atomic>`
- `<algorithm>`
- `<cmath>`
- `<cstring>`
- `<vector>`

**Declarations:**

`static constexpr int Edge = 320`

`static constexpr int Capacity = Edge * Edge * 4`

`static constexpr uint64_t GraceMs = 5000, IntervalMs = 100, FreshMs = 1500`

`static std::pair<int, int> Dimensions(int w, int h)`

---

## src\QuickClip.Capture\ReplayUnion.cpp

**Language:** C++ | **Size:** 46.0 KB | **Lines:** 924

**Imports:**
- `"ReplayUnion.h"`
- `<algorithm>`
- `<array>`
- `<cmath>`
- `<cstring>`
- `<filesystem>`
- `<fstream>`
- `<map>`
- `<memory>`
- `<numeric>`
- *... and 2 more imports*

**Declarations:**

`static bool ReadProofFileId(HANDLE file, uint64_t& volumeSerial, uint64_t& fileIdLow, uint64_t& fileIdHigh) noexcept`

`static bool ExactProofIdentity(HANDLE file, uint64_t volumeSerial, uint64_t fileIdLow, uint64_t fileIdHigh, int64_t bytes) noexcept`

`static int WriteGeneratedReplaySlice(const wchar_t* reference, const wchar_t* destination, const wchar_t* proofPath, int64_t fromUs, int64_t toUs, int64_t epoch, int64_t* startUs, int64_t* endUs, wchar_t* error, int errorLength, int64_t switchUs, int64_t audioEndUs = -1)`

---

## src\QuickClip.Capture\ReplayUnion.h

**Language:** C | **Size:** 752 B | **Lines:** 23

**Imports:**
- `"Engine.h"`

**Declarations:**

---

## src\QuickClip.Capture\VoiceTap.h

**Language:** C | **Size:** 4.8 KB | **Lines:** 119

**Imports:**
- `<algorithm>`
- `<atomic>`
- `<cstdint>`
- `<mutex>`
- `<vector>`

**Declarations:**

---

## src\QuickClip.ObsHost\CooperativeProducer\Producer.cpp

**Language:** C++ | **Size:** 8.2 KB | **Lines:** 191

**Imports:**
- `"Producer.h"`
- `<dxgi1_2.h>`
- `<wrl/client.h>`
- `<memory>`
- `<new>`
- `<atomic>`
- `Microsoft::WRL::ComPtr`

**Declarations:**

---

## src\QuickClip.ObsHost\CooperativeProducer\Producer.h

**Language:** C | **Size:** 2.2 KB | **Lines:** 57

**Imports:**
- `<windows.h>`
- `<d3d11.h>`
- `<cstddef>`
- `<cstdint>`

**Declarations:**

---

## src\QuickClip.ObsHost\CooperativeProducer\README.md

**Language:** Markdown | **Size:** 5.9 KB | **Lines:** 17

**Declarations:**

---

## src\QuickClip.ObsHost\ObsExactSelector.cs

**Language:** C# | **Size:** 3.8 KB | **Lines:** 74

**Imports:**
- `System.Runtime.InteropServices`
- `System.Diagnostics`
- `System.Text`
- `QuickClip.Recording.Obs`

**Declarations:**

---

## src\QuickClip.ObsHost\ObsGamePlaceholder.cs

**Language:** C# | **Size:** 7.2 KB | **Lines:** 106

**Imports:**
- `System.Runtime.InteropServices`

**Declarations:**

---

## src\QuickClip.ObsHost\ObsGameScene.cs

**Language:** C# | **Size:** 10.1 KB | **Lines:** 191

**Imports:**
- `System.Runtime.InteropServices`
- `QuickClip.Recording.Obs`

**Declarations:**

---

## src\QuickClip.ObsHost\ObsHookTarget.cs

**Language:** C# | **Size:** 7.1 KB | **Lines:** 165

**Imports:**
- `System.Globalization`
- `System.IO.MemoryMappedFiles`
- `System.Runtime.InteropServices`
- `Microsoft.Win32.SafeHandles`
- `QuickClip.Recording.Obs`

**Declarations:**

---

## src\QuickClip.ObsHost\ObsPrivateGameTrial.cs

**Language:** C# | **Size:** 8.4 KB | **Lines:** 159

**Imports:**
- `System.Diagnostics`
- `System.Security.Principal`
- `QuickClip.Recording.Obs`

**Declarations:**

---

## src\QuickClip.ObsHost\ObsPrivateInitLayout.cs

**Language:** C# | **Size:** 11.9 KB | **Lines:** 230

**Imports:**
- `System.ComponentModel`
- `System.Runtime.InteropServices`
- `System.Security.AccessControl`
- `System.Security.Principal`
- `Microsoft.Win32.SafeHandles`

**Declarations:**

---

## src\QuickClip.ObsHost\ObsProducerPacing.cs

**Language:** C# | **Size:** 2.8 KB | **Lines:** 48

**Imports:**
- `System.Diagnostics`

**Declarations:**

---

## src\QuickClip.ObsHost\ObsSceneNtPublisher.cs

**Language:** C# | **Size:** 3.3 KB | **Lines:** 79

**Imports:**
- `System.Runtime.InteropServices`
- `System.Threading.Channels`

**Declarations:**

---

## src\QuickClip.ObsHost\ObsSharedFrame.cs

**Language:** C# | **Size:** 17.4 KB | **Lines:** 323

**Imports:**
- `System.Runtime.InteropServices`
- `System.Diagnostics`
- `QuickClip.Recording.Obs`

**Declarations:**

---

## src\QuickClip.ObsHost\ObsTrialPins.cs

**Language:** C# | **Size:** 14.8 KB | **Lines:** 149

**Declarations:**

---

## src\QuickClip.ObsHost\Program.cs

**Language:** C# | **Size:** 58.6 KB | **Lines:** 1056

**Imports:**
- `System.Runtime.CompilerServices`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text`
- `QuickClip.Recording.Obs`

**Declarations:**

---

## src\QuickClip.ShellExt\ShellExt.cpp

**Language:** C++ | **Size:** 3.1 KB | **Lines:** 107

**Imports:**
- `<windows.h>`
- `<shellapi.h>`
- `<shlwapi.h>`
- `<shobjidl_core.h>`
- `<wrl/implements.h>`
- `<wrl/module.h>`
- `<string>`
- `namespace Microsoft::WRL`

**Declarations:**

`static HMODULE g_module`

`static std::wstring QuickClipExe()`

---

## tests\Native\AvSyncFixture.cpp

**Language:** C++ | **Size:** 21.3 KB | **Lines:** 470

**Imports:**
- `<windows.h>`
- `<d3d11_1.h>`
- `<dxgi1_5.h>`
- `<mmdeviceapi.h>`
- `<audioclient.h>`
- `<wrl/client.h>`
- `<algorithm>`
- `<atomic>`
- `<chrono>`
- `<cmath>`
- *... and 10 more imports*

**Declarations:**

---

## tests\Native\DiscordCompanionHost.cpp

**Language:** C++ | **Size:** 3.5 KB | **Lines:** 75

**Imports:**
- `"../../src/QuickClip.Capture/DiscordSource.h"`
- `<array>`
- `<cstdlib>`
- `<iostream>`

**Declarations:**

---

## tests\Native\DiscordLayoutTests.cpp

**Language:** C++ | **Size:** 9.2 KB | **Lines:** 198

**Imports:**
- `"../../src/QuickClip.Capture/DiscordLayout.h"`
- `<cassert>`
- `<cmath>`
- `<iostream>`
- `namespace qc`

**Declarations:**

---

## tests\Native\LegacyMicEndpointTests.cpp

**Language:** C++ | **Size:** 2.4 KB | **Lines:** 78

**Imports:**
- `"../../src/QuickClip.Capture/Audio.h"`
- `<cassert>`
- `<future>`
- `<iostream>`

**Declarations:**

`static void ExplicitPriorityOnDefaultChange()`

`static void ReleaseOnEarlyExit()`

`static void ConcurrentClaims()`

---

## tests\Native\ObsConsumerPacingTests.cpp

**Language:** C++ | **Size:** 2.3 KB | **Lines:** 39

**Imports:**
- `"../../src/QuickClip.Capture/ObsConsumerPacing.h"`
- `<cassert>`
- `<iostream>`

**Declarations:**

---

## tests\Native\ObsContentHealthTests.cpp

**Language:** C++ | **Size:** 3.0 KB | **Lines:** 72

**Imports:**
- `"../../src/QuickClip.Capture/ObsContentSampler.h"`
- `<cassert>`
- `<iostream>`
- `<array>`

**Declarations:**

`static void Policy()`

`static void Gpu()`

---

## tests\Native\ObsContentSnapshotTests.cpp

**Language:** C++ | **Size:** 1.9 KB | **Lines:** 42

**Imports:**
- `"../../src/QuickClip.Capture/ObsContentSnapshot.h"`
- `<cassert>`
- `<iostream>`

**Declarations:**

---

## tests\Native\ObsDisplayAuthorityTests.cpp

**Language:** C++ | **Size:** 12.5 KB | **Lines:** 270

**Imports:**
- `"../../src/QuickClip.Capture/ObsDisplayAuthority.h"`
- `<cstdlib>`
- `<iostream>`
- `<map>`

**Declarations:**

---

## tests\Native\ObsWgcMotionProbe.cpp

**Language:** C++ | **Size:** 7.1 KB | **Lines:** 132

**Imports:**
- `"../../src/QuickClip.Capture/ObsContentSampler.h"`
- `<dwmapi.h>`
- `<windows.graphics.capture.interop.h>`
- `<windows.graphics.directx.direct3d11.interop.h>`
- `<winrt/Windows.Foundation.h>`
- `<winrt/Windows.Graphics.Capture.h>`
- `<winrt/Windows.Graphics.DirectX.Direct3D11.h>`
- `<iostream>`
- `<string>`
- `<stdexcept>`
- *... and 1 more imports*

**Declarations:**

`static bool Current(HWND hwnd, DWORD pid, DWORD thread, HANDLE process, uint64_t created, const std::wstring& title, HMONITOR monitor)`

`static int Run(int argc,wchar_t** argv)`

---

## tests\QuickClip.Tests\AcceptanceGalleryProjectionTests.cs

**Language:** C# | **Size:** 3.3 KB | **Lines:** 57

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.NativeUi`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\AcceptanceGameDetailsTests.cs

**Language:** C# | **Size:** 17.8 KB | **Lines:** 252

**Imports:**
- `System.IO`
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QuickClip.Discovery`
- *... and 3 more imports*

**Declarations:**

---

## tests\QuickClip.Tests\AcceptanceKeycapRenderTests.cs

**Language:** C# | **Size:** 8.2 KB | **Lines:** 119

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.NativeUi`
- `QuickClip.Themes`

**Declarations:**

---

## tests\QuickClip.Tests\AddedSoundTests.cs

**Language:** C# | **Size:** 6.1 KB | **Lines:** 135

**Imports:**
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\AnimatedRevealTests.cs

**Language:** C# | **Size:** 1.7 KB | **Lines:** 41

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Controls`

**Declarations:**

---

## tests\QuickClip.Tests\AppVolumeTests.cs

**Language:** C# | **Size:** 4.6 KB | **Lines:** 123

**Imports:**
- `QuickClip.Mpv`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\AudioRoutingPersistenceTests.cs

**Language:** C# | **Size:** 1.7 KB | **Lines:** 38

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\AudioRoutingTests.cs

**Language:** C# | **Size:** 11.3 KB | **Lines:** 235

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\AudioRoutingTransactionTests.cs

**Language:** C# | **Size:** 6.5 KB | **Lines:** 127

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\AudioSourcePlanTests.cs

**Language:** C# | **Size:** 8.6 KB | **Lines:** 207

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\AutomaticRemuxAdmissionTests.cs

**Language:** C# | **Size:** 3.7 KB | **Lines:** 110

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\AvSyncOracle.cs

**Language:** C# | **Size:** 11.6 KB | **Lines:** 247

**Imports:**
- `System.Globalization`
- `System.Text.Json`

**Declarations:**

---

## tests\QuickClip.Tests\AvSyncOracleTests.cs

**Language:** C# | **Size:** 8.7 KB | **Lines:** 186

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\BackgroundActivityTests.cs

**Language:** C# | **Size:** 1.3 KB | **Lines:** 27

**Imports:**
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\BetaLibraryPresentationTests.cs

**Language:** C# | **Size:** 11.4 KB | **Lines:** 176

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- `QuickClip.Web`
- `System.Runtime.InteropServices`

**Declarations:**

---

## tests\QuickClip.Tests\BetaOwnerWave1Contracts.cs

**Language:** C# | **Size:** 3.0 KB | **Lines:** 55

**Imports:**
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\BetaRecordingPolicyTests.cs

**Language:** C# | **Size:** 6.0 KB | **Lines:** 118

**Imports:**
- `System.Runtime.InteropServices`
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\BetaUiLifecycleTests.cs

**Language:** C# | **Size:** 5.1 KB | **Lines:** 101

**Imports:**
- `System.IO`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.NativeUi`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\C35OwnerUiGeometryTests.cs

**Language:** C# | **Size:** 10.1 KB | **Lines:** 212

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Interop`
- `System.Windows.Media`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\C38OverlapRecoveryTests.cs

**Language:** C# | **Size:** 3.8 KB | **Lines:** 80

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\CameraPlacementTests.cs

**Language:** C# | **Size:** 16.2 KB | **Lines:** 287

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\CameraSettingsTests.cs

**Language:** C# | **Size:** 12.7 KB | **Lines:** 251

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Interop`
- `System.Windows.Media`
- `System.Windows.Threading`
- `System.Reflection`
- `QuickClip.Recording`
- `QuickClip.Shell`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\CaptureAlertPolicyTests.cs

**Language:** C# | **Size:** 4.2 KB | **Lines:** 81

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\CaptureEngineTests.cs

**Language:** C# | **Size:** 72.5 KB | **Lines:** 1314

**Imports:**
- `System.Windows.Media`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\CaptureHealthSignalTests.cs

**Language:** C# | **Size:** 5.6 KB | **Lines:** 130

**Imports:**
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\CapturePolicyTests.cs

**Language:** C# | **Size:** 2.7 KB | **Lines:** 56

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\CaptureRecoveryPolicyTests.cs

**Language:** C# | **Size:** 4.7 KB | **Lines:** 69

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\CaptureSourcePolicyTests.cs

**Language:** C# | **Size:** 21.1 KB | **Lines:** 395

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\CatalogExecutableApprovalTests.cs

**Language:** C# | **Size:** 6.2 KB | **Lines:** 116

**Imports:**
- `QuickClip.Discovery`

**Declarations:**

---

## tests\QuickClip.Tests\CatalogSourceMutationTests.cs

**Language:** C# | **Size:** 12.6 KB | **Lines:** 233

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\ClipAnnotationActionsTests.cs

**Language:** C# | **Size:** 3.5 KB | **Lines:** 70

**Imports:**
- `QuickClip.Gallery`

**Declarations:**

---

## tests\QuickClip.Tests\ClipDeletionTests.cs

**Language:** C# | **Size:** 4.9 KB | **Lines:** 103

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\ClipDetailsAutosaveTests.cs

**Language:** C# | **Size:** 7.6 KB | **Lines:** 160

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Threading`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\ClipDetailsEditorClearTests.cs

**Language:** C# | **Size:** 1.4 KB | **Lines:** 36

**Imports:**
- `System.Windows`
- `QuickClip.Gallery`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\ClipDetailsTests.cs

**Language:** C# | **Size:** 7.4 KB | **Lines:** 142

**Imports:**
- `System.Text.Json.Nodes`
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Gallery`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\ClipEditDraftTests.cs

**Language:** C# | **Size:** 6.1 KB | **Lines:** 126

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\ClipFeedbackTests.cs

**Language:** C# | **Size:** 37.3 KB | **Lines:** 725

**Imports:**
- `System.Windows`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\ClipNamingTests.cs

**Language:** C# | **Size:** 8.8 KB | **Lines:** 173

**Imports:**
- `QuickClip.Gallery`

**Declarations:**

---

## tests\QuickClip.Tests\ClipOverlayDurationTests.cs

**Language:** C# | **Size:** 1.8 KB | **Lines:** 48

**Imports:**
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\ClipSoundTests.cs

**Language:** C# | **Size:** 922 B | **Lines:** 22

**Imports:**
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\CustomNotificationSoundTests.cs

**Language:** C# | **Size:** 3.0 KB | **Lines:** 63

**Imports:**
- `System.Buffers.Binary`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\DesktopCapturePolicyTests.cs

**Language:** C# | **Size:** 6.5 KB | **Lines:** 122

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\DevelopmentDiagnosticsTests.cs

**Language:** C# | **Size:** 3.1 KB | **Lines:** 61

**Declarations:**

---

## tests\QuickClip.Tests\DiagnosticSessionTests.cs

**Language:** C# | **Size:** 24.2 KB | **Lines:** 360

**Imports:**
- `System.Diagnostics`
- `System.IO.Compression`
- `System.Text.Json`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\DiscordDisplayAuthorizationTests.cs

**Language:** C# | **Size:** 9.7 KB | **Lines:** 156

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Recording.Companion`

**Declarations:**

---

## tests\QuickClip.Tests\DiscordGroupPolicyTests.cs

**Language:** C# | **Size:** 32.4 KB | **Lines:** 636

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Recording.Companion`

**Declarations:**

---

## tests\QuickClip.Tests\DiscordLayoutSettingsTests.cs

**Language:** C# | **Size:** 18.0 KB | **Lines:** 341

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Runtime.InteropServices`
- `QuickClip.Recording`
- `QuickClip.Recording.Companion`
- `QuickClip.Views`
- `Xunit.Abstractions`

**Declarations:**

---

## tests\QuickClip.Tests\DiscordMinimizedCaptureSourceTests.cs

**Language:** C# | **Size:** 2.7 KB | **Lines:** 50

**Declarations:**

---

## tests\QuickClip.Tests\DiscordReplayLayoutTests.cs

**Language:** C# | **Size:** 11.8 KB | **Lines:** 185

**Imports:**
- `System.Globalization`
- `System.Runtime.InteropServices`
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\DisplayAndFeedbackAuditTests.cs

**Language:** C# | **Size:** 36.1 KB | **Lines:** 640

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation.Peers`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Threading`
- `QuickClip.Recording`
- `QuickClip.Shell`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\DisplaySelectionTests.cs

**Language:** C# | **Size:** 11.1 KB | **Lines:** 192

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Views`
- `System.Windows.Controls`

**Declarations:**

---

## tests\QuickClip.Tests\EditorPartsTests.cs

**Language:** C# | **Size:** 10.2 KB | **Lines:** 177

**Imports:**
- `QuickClip.Media`
- `QuickClip.Library`
- `QuickClip.Gallery`
- `System.Text.Json`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\EditorPlaybackTests.cs

**Language:** C# | **Size:** 1.3 KB | **Lines:** 32

**Imports:**
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\EditorPreviewInitializationTests.cs

**Language:** C# | **Size:** 19.2 KB | **Lines:** 402

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Threading`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Mpv`
- `QuickClip.Recording`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\EditorRangeExportSpanTests.cs

**Language:** C# | **Size:** 1.6 KB | **Lines:** 53

**Imports:**
- `QuickClip.Media`
- `Xunit`

**Declarations:**

---

## tests\QuickClip.Tests\EditorRetentionDiagnosticsTests.cs

**Language:** C# | **Size:** 5.0 KB | **Lines:** 106

**Imports:**
- `System.Runtime.CompilerServices`
- `System.Text.Json`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `Xunit.Abstractions`

**Declarations:**

---

## tests\QuickClip.Tests\EditorSourceTests.cs

**Language:** C# | **Size:** 8.1 KB | **Lines:** 145

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Shell`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\EditorTimelineInteractionTests.cs

**Language:** C# | **Size:** 1.9 KB | **Lines:** 50

**Imports:**
- `System.Windows.Input`
- `QuickClip.Controls`

**Declarations:**

---

## tests\QuickClip.Tests\EncoderAvailabilityDispatcherTests.cs

**Language:** C# | **Size:** 1.4 KB | **Lines:** 33

**Declarations:**

---

## tests\QuickClip.Tests\EndpointAudioTests.cs

**Language:** C# | **Size:** 8.2 KB | **Lines:** 165

**Imports:**
- `System.Runtime.InteropServices`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\EpicManifestTests.cs

**Language:** C# | **Size:** 12.2 KB | **Lines:** 200

**Imports:**
- `System.Text.Json`
- `QuickClip.Discovery`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\ExploreEditorHiddenTests.cs

**Language:** C# | **Size:** 34.5 KB | **Lines:** 439

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Media`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\ExploreIndependentQualificationTests.cs

**Language:** C# | **Size:** 14.4 KB | **Lines:** 244

**Imports:**
- `System.Reflection`
- `System.ComponentModel`
- `System.Windows.Input`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `System.Windows.Threading`
- `QuickClip.NativeUi`
- *... and 3 more imports*

**Declarations:**

---

## tests\QuickClip.Tests\ExploreRecordingPolicyTests.cs

**Language:** C# | **Size:** 2.0 KB | **Lines:** 49

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\ExportTests.cs

**Language:** C# | **Size:** 19.6 KB | **Lines:** 398

**Imports:**
- `QuickClip.Media`
- `QuickClip.Gallery`

**Declarations:**

---

## tests\QuickClip.Tests\ExternalPlayerTests.cs

**Language:** C# | **Size:** 4.8 KB | **Lines:** 111

**Imports:**
- `System.ComponentModel`
- `System.Diagnostics`
- `QuickClip.NativeUi`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\FB1203ReorderTests.cs

**Language:** C# | **Size:** 21.3 KB | **Lines:** 430

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Documents`
- `System.Windows.Input`
- `System.Windows.Interop`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\FeedbackAssetDecodeTests.cs

**Language:** C# | **Size:** 6.0 KB | **Lines:** 121

**Imports:**
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Media`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\FeedbackRendererTests.cs

**Language:** C# | **Size:** 34.3 KB | **Lines:** 631

**Imports:**
- `System.Runtime.InteropServices`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Media.Animation`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QuickClip.Media`
- `QuickClip.Recording`
- *... and 1 more imports*

**Declarations:**

---

## tests\QuickClip.Tests\FriendlyDurationTests.cs

**Language:** C# | **Size:** 926 B | **Lines:** 25

**Declarations:**

---

## tests\QuickClip.Tests\FrontendWindowAcceptanceTests.cs

**Language:** C# | **Size:** 24.4 KB | **Lines:** 445

**Imports:**
- `System.Windows`
- `System.Windows.Threading`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `QuickClip.Shell`
- `QuickClip.Themes`
- `QuickClip.Views`
- `Xunit.Abstractions`

**Declarations:**

---

## tests\QuickClip.Tests\GalleryChronologyTests.cs

**Language:** C# | **Size:** 5.9 KB | **Lines:** 118

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\GalleryDayFeedTests.cs

**Language:** C# | **Size:** 9.8 KB | **Lines:** 184

**Imports:**
- `QuickClip.Gallery`

**Declarations:**

---

## tests\QuickClip.Tests\GalleryDiskFolderTests.cs

**Language:** C# | **Size:** 17.6 KB | **Lines:** 302

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.NativeUi`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\GalleryFolderSortTests.cs

**Language:** C# | **Size:** 784 B | **Lines:** 17

**Declarations:**

---

## tests\QuickClip.Tests\GalleryHoverLifetimeTests.cs

**Language:** C# | **Size:** 9.8 KB | **Lines:** 205

**Imports:**
- `System.Diagnostics`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Threading`
- `QuickClip.Media`
- `QuickClip.Mpv`
- `QuickClip.NativeUi`
- `QuickClip.Web`
- `Xunit.Abstractions`

**Declarations:**

---

## tests\QuickClip.Tests\GalleryMetadataAutosaveTests.cs

**Language:** C# | **Size:** 5.7 KB | **Lines:** 132

**Imports:**
- `System.Windows.Controls`
- `System.Windows.Threading`
- `QuickClip.Gallery`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\GalleryMultiTagFilterTests.cs

**Language:** C# | **Size:** 2.0 KB | **Lines:** 49

**Imports:**
- `QuickClip.Gallery`

**Declarations:**

---

## tests\QuickClip.Tests\GalleryPreviewTests.cs

**Language:** C# | **Size:** 5.8 KB | **Lines:** 149

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Gallery`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\GalleryZoomTests.cs

**Language:** C# | **Size:** 13.6 KB | **Lines:** 288

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QuickClip.Gallery`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\GameCaptureRoutingTests.cs

**Language:** C# | **Size:** 15.5 KB | **Lines:** 303

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\GameCatalogIndexTests.cs

**Language:** C# | **Size:** 8.0 KB | **Lines:** 143

**Imports:**
- `QuickClip.Discovery`

**Declarations:**

---

## tests\QuickClip.Tests\GameCatalogTests.cs

**Language:** C# | **Size:** 27.7 KB | **Lines:** 499

**Imports:**
- `System.Text.Json`
- `QuickClip.Discovery`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\GameClipPathsAndTModLoaderTests.cs

**Language:** C# | **Size:** 12.5 KB | **Lines:** 228

**Imports:**
- `System.Collections.Immutable`
- `QuickClip.Discovery`
- `QuickClip.Library`
- `QuickClip.Mpv`

**Declarations:**

---

## tests\QuickClip.Tests\GameDiscoveryActivationTests.cs

**Language:** C# | **Size:** 11.9 KB | **Lines:** 228

**Imports:**
- `System.Diagnostics`
- `QuickClip.Discovery`
- `Xunit.Abstractions`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\GameDiscoveryCoordinatorTests.cs

**Language:** C# | **Size:** 12.3 KB | **Lines:** 260

**Imports:**
- `QuickClip.Discovery`

**Declarations:**

---

## tests\QuickClip.Tests\GameDiscoveryCountTests.cs

**Language:** C# | **Size:** 2.5 KB | **Lines:** 53

**Imports:**
- `QuickClip.Discovery`

**Declarations:**

---

## tests\QuickClip.Tests\GameObservationTests.cs

**Language:** C# | **Size:** 17.5 KB | **Lines:** 320

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\GameRecordingProfileTests.cs

**Language:** C# | **Size:** 12.0 KB | **Lines:** 225

**Imports:**
- `System.Collections.Immutable`
- `QuickClip.Discovery`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\GamesSettingsViewTests.cs

**Language:** C# | **Size:** 32.7 KB | **Lines:** 638

**Imports:**
- `System.Collections.Immutable`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `QuickClip.Discovery`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\GogDiscoveryTests.cs

**Language:** C# | **Size:** 6.5 KB | **Lines:** 141

**Imports:**
- `QuickClip.Discovery`

**Declarations:**

---

## tests\QuickClip.Tests\GuidedSetupRenderTests.cs

**Language:** C# | **Size:** 16.2 KB | **Lines:** 274

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Recording`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\InterfaceScaleTests.cs

**Language:** C# | **Size:** 790 B | **Lines:** 18

**Imports:**
- `System.Windows`

**Declarations:**

---

## tests\QuickClip.Tests\IsolatedAudioPlanV1Tests.cs

**Language:** C# | **Size:** 7.2 KB | **Lines:** 181

**Imports:**
- `System.Runtime.InteropServices`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\IsolatedAudioPrerequisiteTests.cs

**Language:** C# | **Size:** 3.6 KB | **Lines:** 90

**Imports:**
- `System.Runtime.InteropServices`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\JobStorageBannerTests.cs

**Language:** C# | **Size:** 6.9 KB | **Lines:** 128

**Imports:**
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Shell`
- `System.IO`
- `System.Text.Json`

**Declarations:**

---

## tests\QuickClip.Tests\LauncherDiscoveryTests.cs

**Language:** C# | **Size:** 16.4 KB | **Lines:** 297

**Imports:**
- `System.IO.Compression`
- `System.Text`
- `Microsoft.Data.Sqlite`
- `QuickClip.Discovery`

**Declarations:**

---

## tests\QuickClip.Tests\LegacyMicrophoneStartupPlanTests.cs

**Language:** C# | **Size:** 1.9 KB | **Lines:** 47

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\LibraryCollectionTests.cs

**Language:** C# | **Size:** 55.9 KB | **Lines:** 806

**Imports:**
- `System.Security.Cryptography`
- `System.Text`
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Library`

**Declarations:**

---

## tests\QuickClip.Tests\LibraryGalleryTests.cs

**Language:** C# | **Size:** 10.6 KB | **Lines:** 192

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`

**Declarations:**

---

## tests\QuickClip.Tests\LibraryGameStatisticsTests.cs

**Language:** C# | **Size:** 10.5 KB | **Lines:** 145

**Imports:**
- `System.Runtime.InteropServices`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\LibraryIndexTests.cs

**Language:** C# | **Size:** 25.0 KB | **Lines:** 443

**Imports:**
- `System.Buffers.Binary`
- `System.Security.Cryptography`
- `System.Text`
- `System.Text.Json`
- `Microsoft.Data.Sqlite`
- `QuickClip.Gallery`
- `QuickClip.Library`

**Declarations:**

---

## tests\QuickClip.Tests\LibraryMetadataIsolationTests.cs

**Language:** C# | **Size:** 4.4 KB | **Lines:** 79

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\LibraryMutationIsolationTests.cs

**Language:** C# | **Size:** 13.2 KB | **Lines:** 212

**Imports:**
- `System.Security.Cryptography`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\LibraryNewBadgeTests.cs

**Language:** C# | **Size:** 23.9 KB | **Lines:** 401

**Imports:**
- `System.Diagnostics`
- `System.Reflection`
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\LibraryRemuxTests.cs

**Language:** C# | **Size:** 40.9 KB | **Lines:** 713

**Imports:**
- `System.Security.Cryptography`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\LibrarySourceIsolationTests.cs

**Language:** C# | **Size:** 8.0 KB | **Lines:** 132

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\LibraryTagManagementTests.cs

**Language:** C# | **Size:** 10.4 KB | **Lines:** 207

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`

**Declarations:**

---

## tests\QuickClip.Tests\LiveFreshDefaultsTests.cs

**Language:** C# | **Size:** 2.0 KB | **Lines:** 44

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\LiveIndependentQualificationTests.cs

**Language:** C# | **Size:** 10.9 KB | **Lines:** 200

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- `QuickClip.Web`
- `Xunit.Abstractions`

**Declarations:**

---

## tests\QuickClip.Tests\LogTests.cs

**Language:** C# | **Size:** 9.0 KB | **Lines:** 185

**Imports:**
- `System.Diagnostics`
- `Xunit.Abstractions`

**Declarations:**

---

## tests\QuickClip.Tests\LogicTests.cs

**Language:** C# | **Size:** 5.6 KB | **Lines:** 183

**Imports:**
- `QuickClip.Controls`
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\ManagedLibraryAreaTests.cs

**Language:** C# | **Size:** 23.7 KB | **Lines:** 398

**Imports:**
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\ManagedLibraryControlTests.cs

**Language:** C# | **Size:** 10.8 KB | **Lines:** 186

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Threading`
- `QuickClip.Library`
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\ManagedReplayStorageTests.cs

**Language:** C# | **Size:** 19.1 KB | **Lines:** 372

**Imports:**
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\ManualGameInputTests.cs

**Language:** C# | **Size:** 18.3 KB | **Lines:** 275

**Imports:**
- `QuickClip.Discovery`

**Declarations:**

---

## tests\QuickClip.Tests\MediaFixture.cs

**Language:** C# | **Size:** 4.4 KB | **Lines:** 87

**Imports:**
- `System.Globalization`
- `System.Text.RegularExpressions`

**Declarations:**

---

## tests\QuickClip.Tests\MediaJobsTests.cs

**Language:** C# | **Size:** 12.6 KB | **Lines:** 248

**Imports:**
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\MediaRemuxTests.cs

**Language:** C# | **Size:** 42.5 KB | **Lines:** 744

**Imports:**
- `System.Security.Cryptography`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\MediaTransportTests.cs

**Language:** C# | **Size:** 9.8 KB | **Lines:** 196

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Shapes`
- `QuickClip.Controls`
- `QuickClip.Gallery`
- `QuickClip.Themes`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\MemoryRetentionTests.cs

**Language:** C# | **Size:** 10.6 KB | **Lines:** 227

**Imports:**
- `System.Globalization`
- `System.Text`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\MenuPackageTests.cs

**Language:** C# | **Size:** 2.2 KB | **Lines:** 49

**Imports:**
- `System.Security.Cryptography`
- `System.Text`
- `System.Xml.Linq`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\MicrophoneIndicatorSignalTests.cs

**Language:** C# | **Size:** 5.1 KB | **Lines:** 104

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Shell`
- `QuickClip.Recording.CaptureEngine`

**Declarations:**

---

## tests\QuickClip.Tests\MicrophoneSampleWaveTests.cs

**Language:** C# | **Size:** 2.6 KB | **Lines:** 61

**Imports:**
- `System.Buffers.Binary`
- `QuickClip.Recording`
- `QuickClip.Recording.CaptureEngine`

**Declarations:**

---

## tests\QuickClip.Tests\MicrophoneSignalTests.cs

**Language:** C# | **Size:** 5.2 KB | **Lines:** 117

**Imports:**
- `System.Runtime.InteropServices`
- `QuickClip.Recording`
- `QuickClip.Recording.CaptureEngine`

**Declarations:**

---

## tests\QuickClip.Tests\MkvGalleryCacheTests.cs

**Language:** C# | **Size:** 1.7 KB | **Lines:** 42

**Imports:**
- `QuickClip.Gallery`

**Declarations:**

---

## tests\QuickClip.Tests\ModalDialogTests.cs

**Language:** C# | **Size:** 5.1 KB | **Lines:** 107

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Threading`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\MontagePreviewMediaTests.cs

**Language:** C# | **Size:** 10.3 KB | **Lines:** 177

**Imports:**
- `System.Security.Cryptography`
- `System.Windows.Media.Imaging`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Mpv`

**Declarations:**

---

## tests\QuickClip.Tests\MotionBlurTests.cs

**Language:** C# | **Size:** 3.8 KB | **Lines:** 85

**Imports:**
- `System.Globalization`
- `System.Text.RegularExpressions`
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\MpvSoftwarePreviewTests.cs

**Language:** C# | **Size:** 8.8 KB | **Lines:** 190

**Imports:**
- `System.Collections.Concurrent`
- `System.Diagnostics`
- `System.Security.Cryptography`
- `System.Windows.Media.Imaging`
- `QuickClip.Media`
- `QuickClip.Mpv`
- `QuickClip.Web`
- `Xunit.Abstractions`

**Declarations:**

---

## tests\QuickClip.Tests\MultiRangeExportTests.cs

**Language:** C# | **Size:** 11.7 KB | **Lines:** 248

**Imports:**
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\MultiRangeMetadataTests.cs

**Language:** C# | **Size:** 8.0 KB | **Lines:** 170

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `Xunit`

**Declarations:**

---

## tests\QuickClip.Tests\MuninnIdentityTests.cs

**Language:** C# | **Size:** 8.4 KB | **Lines:** 186

**Imports:**
- `System.IO`
- `System.Reflection`
- `QuickClip.Shell`
- `QuickClip.Updates`
- `Xunit`

**Declarations:**

---

## tests\QuickClip.Tests\MuninnReleaseFeedTests.cs

**Language:** C# | **Size:** 6.6 KB | **Lines:** 144

**Imports:**
- `System.Net`
- `System.Net.Http`
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Updates`

**Declarations:**

---

## tests\QuickClip.Tests\NativeActivityPanelTests.cs

**Language:** C# | **Size:** 5.4 KB | **Lines:** 109

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `QuickClip.Library`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativeAudioPreferencesTests.cs

**Language:** C# | **Size:** 4.1 KB | **Lines:** 82

**Imports:**
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\NativeAudioSourcesTests.cs

**Language:** C# | **Size:** 34.4 KB | **Lines:** 589

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- `QuickClip.Themes`

**Declarations:**

---

## tests\QuickClip.Tests\NativeAudioTimelineTests.cs

**Language:** C# | **Size:** 3.0 KB | **Lines:** 71

**Imports:**
- `System.Runtime.InteropServices`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\NativeBannerSampleTests.cs

**Language:** C# | **Size:** 7.7 KB | **Lines:** 145

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`
- `QuickClip.NativeUi`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\NativeCameraTests.cs

**Language:** C# | **Size:** 1.5 KB | **Lines:** 41

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\NativeDiscordSettingsFinishTests.cs

**Language:** C# | **Size:** 17.9 KB | **Lines:** 310

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- `QuickClip.Recording.Companion`
- *... and 1 more imports*

**Declarations:**

---

## tests\QuickClip.Tests\NativeEditorGainControlTests.cs

**Language:** C# | **Size:** 36.7 KB | **Lines:** 581

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `QuickClip.Media`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativeEditorScopeMediaTests.cs

**Language:** C# | **Size:** 21.3 KB | **Lines:** 345

**Imports:**
- `QuickClip.Media`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\NativeEditorStemMediaTests.cs

**Language:** C# | **Size:** 20.3 KB | **Lines:** 370

**Imports:**
- `System.Diagnostics`
- `System.Security.Cryptography`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Mpv`
- `QuickClip.Recording`
- `QuickClip.Web`
- `Xunit.Abstractions`

**Declarations:**

---

## tests\QuickClip.Tests\NativeExplorerDragOutTests.cs

**Language:** C# | **Size:** 11.4 KB | **Lines:** 162

**Imports:**
- `System.Security.Cryptography`
- `System.Text.Json`
- `System.Windows`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\NativeFeedbackAdmissionTests.cs

**Language:** C# | **Size:** 21.3 KB | **Lines:** 352

**Imports:**
- `System.IO`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Automation.Peers`
- `System.Windows.Automation.Provider`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- *... and 4 more imports*

**Declarations:**

---

## tests\QuickClip.Tests\NativeGainMathTests.cs

**Language:** C# | **Size:** 2.2 KB | **Lines:** 59

**Imports:**
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativeGalleryHoverIntegrationTests.cs

**Language:** C# | **Size:** 9.6 KB | **Lines:** 171

**Imports:**
- `System.Diagnostics`
- `System.Reflection`
- `System.Security.Cryptography`
- `System.Text.Json`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Interop`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- *... and 4 more imports*

**Declarations:**

---

## tests\QuickClip.Tests\NativeGalleryLiveFeedbackTests.cs

**Language:** C# | **Size:** 12.4 KB | **Lines:** 208

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Library`
- `QuickClip.NativeUi`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\NativeGalleryMenuLifecycleTests.cs

**Language:** C# | **Size:** 6.9 KB | **Lines:** 120

**Imports:**
- `QuickClip.NativeUi`
- `System.Reflection`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Input`

**Declarations:**

---

## tests\QuickClip.Tests\NativeGalleryOutputFirstPassTests.cs

**Language:** C# | **Size:** 12.8 KB | **Lines:** 186

**Imports:**
- `System.Reflection`
- `System.Security.Cryptography`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- *... and 1 more imports*

**Declarations:**

---

## tests\QuickClip.Tests\NativeGalleryRefreshTests.cs

**Language:** C# | **Size:** 2.8 KB | **Lines:** 49

**Imports:**
- `QuickClip.Web`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativeGalleryStabilityTests.cs

**Language:** C# | **Size:** 17.5 KB | **Lines:** 292

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Interop`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QuickClip.NativeUi`
- `QuickClip.Web`
- `Xunit.Abstractions`

**Declarations:**

---

## tests\QuickClip.Tests\NativeGalleryVisualComparisonTests.cs

**Language:** C# | **Size:** 7.5 KB | **Lines:** 114

**Imports:**
- `QuickClip.NativeUi`
- `QuickClip.Discovery`
- `QuickClip.Web`
- `System.Reflection`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`

**Declarations:**

---

## tests\QuickClip.Tests\NativeGalleryWatcherTests.cs

**Language:** C# | **Size:** 8.0 KB | **Lines:** 142

**Imports:**
- `QuickClip.NativeUi`
- `QuickClip.Web`
- `QuickClip.Gallery`

**Declarations:**

---

## tests\QuickClip.Tests\NativeGameClipRoutingTests.cs

**Language:** C# | **Size:** 6.7 KB | **Lines:** 101

**Imports:**
- `System.Reflection`
- `System.Security.Cryptography`
- `System.Windows`
- `QuickClip.Discovery`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.NativeUi`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\NativeGameOrganizationFirstPassTests.cs

**Language:** C# | **Size:** 20.6 KB | **Lines:** 291

**Imports:**
- `System.Reflection`
- `System.Security.Cryptography`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Threading`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- *... and 1 more imports*

**Declarations:**

---

## tests\QuickClip.Tests\NativeGamePresentationWave4Tests.cs

**Language:** C# | **Size:** 45.4 KB | **Lines:** 635

**Imports:**
- `System.Collections.Immutable`
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Automation.Peers`
- `System.Windows.Automation.Provider`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- *... and 3 more imports*

**Declarations:**

---

## tests\QuickClip.Tests\NativeGameProfileDialogTests.cs

**Language:** C# | **Size:** 12.0 KB | **Lines:** 256

**Imports:**
- `System.Collections.Immutable`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `QuickClip.Discovery`
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\NativeGamesWorkspaceTests.cs

**Language:** C# | **Size:** 26.9 KB | **Lines:** 422

**Imports:**
- `System.IO`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.NativeUi`
- `QuickClip.Discovery`

**Declarations:**

---

## tests\QuickClip.Tests\NativeInteractionOverlayTests.cs

**Language:** C# | **Size:** 8.0 KB | **Lines:** 125

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\NativeLibraryDialogFeedbackTests.cs

**Language:** C# | **Size:** 24.8 KB | **Lines:** 367

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativeManualGameActionsTests.cs

**Language:** C# | **Size:** 18.6 KB | **Lines:** 317

**Imports:**
- `System.IO`
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `QuickClip.Discovery`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativeMontageCompletionTests.cs

**Language:** C# | **Size:** 9.9 KB | **Lines:** 176

**Imports:**
- `System.Security.Cryptography`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\NativeMontageOverlayTests.cs

**Language:** C# | **Size:** 6.2 KB | **Lines:** 108

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativeNotificationPageTests.cs

**Language:** C# | **Size:** 50.9 KB | **Lines:** 808

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- *... and 2 more imports*

**Declarations:**

---

## tests\QuickClip.Tests\NativeNotificationRichTests.cs

**Language:** C# | **Size:** 14.8 KB | **Lines:** 255

**Imports:**
- `System.Globalization`
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `QuickClip.NativeUi`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\NativeOverlapReviewTests.cs

**Language:** C# | **Size:** 47.5 KB | **Lines:** 803

**Imports:**
- `System.Diagnostics`
- `System.Globalization`
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Automation.Peers`
- `System.Windows.Automation.Provider`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Documents`
- *... and 10 more imports*

**Declarations:**

---

## tests\QuickClip.Tests\NativeOverlayDialogSourceTests.cs

**Language:** C# | **Size:** 964 B | **Lines:** 20

**Declarations:**

---

## tests\QuickClip.Tests\NativeOverlayTests.cs

**Language:** C# | **Size:** 9.4 KB | **Lines:** 173

**Imports:**
- `QuickClip.NativeUi`
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`

**Declarations:**

---

## tests\QuickClip.Tests\NativeOwnerFeedbackTests.cs

**Language:** C# | **Size:** 12.0 KB | **Lines:** 188

**Imports:**
- `QuickClip.NativeUi`
- `QuickClip.Web`
- `System.Windows`
- `System.Windows.Media.Imaging`
- `System.Windows.Media`
- `System.Windows.Controls`
- `System.Windows.Automation`
- `System.Reflection`

**Declarations:**

---

## tests\QuickClip.Tests\NativePointerSliderTests.cs

**Language:** C# | **Size:** 3.6 KB | **Lines:** 71

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Markup`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativePreviewGateTests.cs

**Language:** C# | **Size:** 6.4 KB | **Lines:** 130

**Imports:**
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativeProjectClipChooserTests.cs

**Language:** C# | **Size:** 43.3 KB | **Lines:** 606

**Imports:**
- `System.Security.Cryptography`
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Media`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- *... and 2 more imports*

**Declarations:**

---

## tests\QuickClip.Tests\NativeRangeMathTests.cs

**Language:** C# | **Size:** 2.2 KB | **Lines:** 45

**Imports:**
- `QuickClip.Media`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativeRecorderIntegrationTests.cs

**Language:** C# | **Size:** 4.8 KB | **Lines:** 77

**Imports:**
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\NativeRecorderSettingsWave2PersistenceTests.cs

**Language:** C# | **Size:** 8.2 KB | **Lines:** 162

**Imports:**
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- `QuickClip.Recording.Companion`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\NativeRecorderSettingsWave2Tests.cs

**Language:** C# | **Size:** 12.5 KB | **Lines:** 229

**Imports:**
- `QuickClip.NativeUi`
- `QuickClip.Recording.Companion`
- `QuickClip.Shell`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\NativeRecordingFolderOverlayTests.cs

**Language:** C# | **Size:** 11.5 KB | **Lines:** 175

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QuickClip.NativeUi`
- *... and 1 more imports*

**Declarations:**

---

## tests\QuickClip.Tests\NativeRecordingPreviewPanelTests.cs

**Language:** C# | **Size:** 28.6 KB | **Lines:** 536

**Imports:**
- `System.Windows`
- `System.Windows.Automation.Peers`
- `System.Windows.Controls`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `System.Diagnostics`
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\NativeRecoveryFeedbackTests.cs

**Language:** C# | **Size:** 9.9 KB | **Lines:** 180

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Media`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativeResponsiveWaveTests.cs

**Language:** C# | **Size:** 24.6 KB | **Lines:** 379

**Imports:**
- `QuickClip.NativeUi`
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Themes`

**Declarations:**

---

## tests\QuickClip.Tests\NativeRetainedReplayPreviewTests.cs

**Language:** C# | **Size:** 11.3 KB | **Lines:** 178

**Imports:**
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\NativeSettingsAcceptanceRecTests.cs

**Language:** C# | **Size:** 23.4 KB | **Lines:** 441

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Automation.Peers`
- `System.Windows.Automation.Provider`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- *... and 4 more imports*

**Declarations:**

---

## tests\QuickClip.Tests\NativeSettingsPresentationTests.Camera.cs

**Language:** C# | **Size:** 45.8 KB | **Lines:** 825

**Imports:**
- `System.IO`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\NativeSettingsPresentationTests.Diagnostics.cs

**Language:** C# | **Size:** 12.9 KB | **Lines:** 240

**Imports:**
- `System.IO`
- `System.Runtime.InteropServices`
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\NativeSettingsPresentationTests.ExploreRecording.cs

**Language:** C# | **Size:** 7.2 KB | **Lines:** 136

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Threading`
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\NativeSettingsPresentationTests.Rec05Journeys.cs

**Language:** C# | **Size:** 8.9 KB | **Lines:** 176

**Imports:**
- `System.IO`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `QuickClip.NativeUi`
- `QuickClip.Themes`
- `QuickClip.Updates`

**Declarations:**

---

## tests\QuickClip.Tests\NativeSettingsPresentationTests.SettingsCleanup.cs

**Language:** C# | **Size:** 10.5 KB | **Lines:** 177

**Imports:**
- `System.Globalization`
- `System.Windows`
- `System.Windows.Media`
- `System.Windows.Automation.Peers`
- `System.Windows.Automation.Provider`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativeSettingsPresentationTests.V22Assets.cs

**Language:** C# | **Size:** 4.0 KB | **Lines:** 82

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `System.Windows.Threading`
- `QuickClip.NativeUi`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\NativeSettingsPresentationTests.V22P8.cs

**Language:** C# | **Size:** 6.9 KB | **Lines:** 125

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.NativeUi`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\NativeSettingsPresentationTests.cs

**Language:** C# | **Size:** 54.5 KB | **Lines:** 935

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- `QuickClip.Themes`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\NativeSettingsRecordingBindingsTests.cs

**Language:** C# | **Size:** 24.5 KB | **Lines:** 424

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `System.Windows.Threading`
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\NativeSettingsServiceBindingsTests.cs

**Language:** C# | **Size:** 10.4 KB | **Lines:** 194

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Shell`
- `System.Windows.Automation`
- `System.Windows.Controls.Primitives`
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\NativeSettingsThemeWorkflowTests.cs

**Language:** C# | **Size:** 32.2 KB | **Lines:** 567

**Imports:**
- `System.IO`
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Input`
- `System.Windows.Media`
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- *... and 1 more imports*

**Declarations:**

---

## tests\QuickClip.Tests\NativeSetupCompletionPresentationTests.cs

**Language:** C# | **Size:** 2.8 KB | **Lines:** 62

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativeSharedRangeTests.cs

**Language:** C# | **Size:** 12.6 KB | **Lines:** 288

**Imports:**
- `System.Runtime.InteropServices`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\NativeShellActivityTests.cs

**Language:** C# | **Size:** 17.0 KB | **Lines:** 276

**Imports:**
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- `QuickClip.Updates`

**Declarations:**

---

## tests\QuickClip.Tests\NativeShellChromeTests.cs

**Language:** C# | **Size:** 23.3 KB | **Lines:** 391

**Imports:**
- `QuickClip.NativeUi`
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `System.Windows.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\NativeShellStorageTests.cs

**Language:** C# | **Size:** 11.8 KB | **Lines:** 208

**Imports:**
- `System.Runtime.InteropServices`
- `QuickClip.Library`
- `QuickClip.Recording`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\NativeSoundWaveLifetimeTests.cs

**Language:** C# | **Size:** 5.3 KB | **Lines:** 86

**Imports:**
- `System.Reflection`
- `System.Security.Cryptography`
- `System.Windows.Controls`
- `QuickClip.Media`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativeStorageAccountingTests.cs

**Language:** C# | **Size:** 2.6 KB | **Lines:** 51

**Imports:**
- `System.Runtime.InteropServices`
- `QuickClip.Library`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\NativeThemeAuthoringTests.cs

**Language:** C# | **Size:** 10.4 KB | **Lines:** 197

**Imports:**
- `System.IO`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `QuickClip.NativeUi`
- `QuickClip.Themes`

**Declarations:**

---

## tests\QuickClip.Tests\NativeThemeCardTests.cs

**Language:** C# | **Size:** 22.2 KB | **Lines:** 409

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Media`
- `QuickClip.NativeUi`
- `QuickClip.Themes`

**Declarations:**

---

## tests\QuickClip.Tests\NativeThemePreferencesTests.cs

**Language:** C# | **Size:** 27.4 KB | **Lines:** 429

**Imports:**
- `QuickClip.NativeUi`
- `QuickClip.Themes`
- `System.Windows.Media`

**Declarations:**

---

## tests\QuickClip.Tests\NativeTrashBatchMediaTests.cs

**Language:** C# | **Size:** 13.1 KB | **Lines:** 189

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`
- `System.Security.Cryptography`

**Declarations:**

---

## tests\QuickClip.Tests\NativeTrashJournalTests.cs

**Language:** C# | **Size:** 12.0 KB | **Lines:** 188

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `Xunit`

**Declarations:**

---

## tests\QuickClip.Tests\NativeTrashPolicyAdmissionTests.cs

**Language:** C# | **Size:** 12.6 KB | **Lines:** 188

**Imports:**
- `System.Reflection`
- `System.Security.Cryptography`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativeTrashWorkspaceTests.cs

**Language:** C# | **Size:** 7.3 KB | **Lines:** 119

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `QuickClip.Library`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativeUtilityOverlayTests.cs

**Language:** C# | **Size:** 5.2 KB | **Lines:** 98

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Automation.Peers`
- `System.Windows.Controls`
- `System.Windows.Media`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\NativeVii01ShellTests.cs

**Language:** C# | **Size:** 4.5 KB | **Lines:** 87

**Imports:**
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\ObsAcquisitionDiagnosticsTests.cs

**Language:** C# | **Size:** 9.2 KB | **Lines:** 152

**Imports:**
- `System.Reflection`

**Declarations:**

---

## tests\QuickClip.Tests\ObsAutomaticAdmissionTests.cs

**Language:** C# | **Size:** 8.7 KB | **Lines:** 190

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Recording.Obs`

**Declarations:**

---

## tests\QuickClip.Tests\ObsExactSelectorTests.cs

**Language:** C# | **Size:** 2.2 KB | **Lines:** 46

**Imports:**
- `System.Reflection`

**Declarations:**

---

## tests\QuickClip.Tests\ObsFallbackSafetyTests.cs

**Language:** C# | **Size:** 13.5 KB | **Lines:** 265

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Recording.Obs`
- `Xunit`

**Declarations:**

---

## tests\QuickClip.Tests\ObsGameBridgeTests.cs

**Language:** C# | **Size:** 12.3 KB | **Lines:** 198

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `QuickClip.Recording`
- `QuickClip.Recording.Obs`
- `QuickClip.Media`
- `Xunit.Abstractions`

**Declarations:**

---

## tests\QuickClip.Tests\ObsGameTargetTests.cs

**Language:** C# | **Size:** 37.0 KB | **Lines:** 755

**Imports:**
- `System.Runtime.InteropServices`
- `QuickClip.Recording.Obs`

**Declarations:**

---

## tests\QuickClip.Tests\ObsHookEpochTests.cs

**Language:** C# | **Size:** 7.6 KB | **Lines:** 163

**Imports:**
- `QuickClip.Recording.Obs`

**Declarations:**

---

## tests\QuickClip.Tests\ObsHostProcessTests.cs

**Language:** C# | **Size:** 34.6 KB | **Lines:** 615

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text`
- `Microsoft.Win32`
- `QuickClip.Recording.Obs`
- `Xunit.Abstractions`

**Declarations:**

---

## tests\QuickClip.Tests\ObsMemoryDiagnosticsTests.cs

**Language:** C# | **Size:** 15.8 KB | **Lines:** 321

**Imports:**
- `System.ComponentModel`
- `System.Diagnostics`
- `Microsoft.Win32.SafeHandles`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\ObsModuleLocalUpdaterTests.cs

**Language:** C# | **Size:** 9.0 KB | **Lines:** 191

**Imports:**
- `System.Reflection`
- `System.Runtime.ExceptionServices`
- `System.Runtime.InteropServices`
- `System.Security.Principal`
- `System.Security.AccessControl`
- `System.Diagnostics`
- `Xunit.Abstractions`

**Declarations:**

---

## tests\QuickClip.Tests\ObsNtBrokerLeaseTests.cs

**Language:** C# | **Size:** 11.7 KB | **Lines:** 260

**Imports:**
- `System.Buffers.Binary`
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `Microsoft.Win32.SafeHandles`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Recording.Obs`

**Declarations:**

---

## tests\QuickClip.Tests\ObsNtTransportTests.cs

**Language:** C# | **Size:** 9.9 KB | **Lines:** 227

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `QuickClip.Recording`
- `QuickClip.Recording.Obs`

**Declarations:**

---

## tests\QuickClip.Tests\ObsPrivateInitLayoutTests.cs

**Language:** C# | **Size:** 10.7 KB | **Lines:** 214

**Imports:**
- `System.Diagnostics`
- `System.Reflection`
- `System.Runtime.ExceptionServices`
- `System.Security.Principal`
- `QuickClip.Recording.Obs`
- `Xunit.Abstractions`

**Declarations:**

---

## tests\QuickClip.Tests\ObsProducerPacingTests.cs

**Language:** C# | **Size:** 2.8 KB | **Lines:** 39

**Imports:**
- `System.Diagnostics`
- `System.Reflection`
- `QuickClip.Recording.Obs`

**Declarations:**

---

## tests\QuickClip.Tests\ObsStockModuleGateTests.cs

**Language:** C# | **Size:** 5.3 KB | **Lines:** 107

**Imports:**
- `QuickClip.Recording.Obs`
- `Xunit`

**Declarations:**

---

## tests\QuickClip.Tests\OfflineReplayJourneyFinishTests.cs

**Language:** C# | **Size:** 8.6 KB | **Lines:** 154

**Imports:**
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\OptInTests.cs

**Language:** C# | **Size:** 1.5 KB | **Lines:** 35

**Declarations:**

---

## tests\QuickClip.Tests\OwnedBundledObsBaselineTests.cs

**Language:** C# | **Size:** 10.5 KB | **Lines:** 162

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Recording.Obs`
- `MuninnE2E`

**Declarations:**

---

## tests\QuickClip.Tests\OwnedCapturePerformanceTests.cs

**Language:** C# | **Size:** 18.7 KB | **Lines:** 293

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text.Json`
- `System.Windows`
- `System.Windows.Interop`
- `System.Windows.Media`
- `System.Windows.Threading`
- `QuickClip.Media`
- `QuickClip.Recording`
- *... and 1 more imports*

**Declarations:**

---

## tests\QuickClip.Tests\OwnedPortalObsMemoryTests.cs

**Language:** C# | **Size:** 10.4 KB | **Lines:** 173

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Recording`
- `QuickClip.Recording.Obs`

**Declarations:**

---

## tests\QuickClip.Tests\OwnedPortalObsProbeTests.cs

**Language:** C# | **Size:** 7.8 KB | **Lines:** 124

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Recording`
- `QuickClip.Recording.Obs`

**Declarations:**

---

## tests\QuickClip.Tests\OwnedUtilityFixtureTests.cs

**Language:** C# | **Size:** 12.0 KB | **Lines:** 220

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\OwnedWgcReferenceMemoryTests.cs

**Language:** C# | **Size:** 10.2 KB | **Lines:** 172

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Media`
- `QuickClip.Recording`
- `MuninnE2E`

**Declarations:**

---

## tests\QuickClip.Tests\Pass4OwnerFeedbackTests.cs

**Language:** C# | **Size:** 2.9 KB | **Lines:** 55

**Imports:**
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\PassiveGameObservationTests.cs

**Language:** C# | **Size:** 4.1 KB | **Lines:** 84

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\PersonalCaptureGuidanceTests.cs

**Language:** C# | **Size:** 6.1 KB | **Lines:** 118

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\PersonalProfileMigrationTests.cs

**Language:** C# | **Size:** 60.7 KB | **Lines:** 1016

**Imports:**
- `System.Security.Cryptography`
- `System.Text`
- `System.Text.Json`
- `System.Text.Json.Nodes`
- `Microsoft.Data.Sqlite`
- `QuickClip.Library`
- `QuickClip.Updates`

**Declarations:**

---

## tests\QuickClip.Tests\PersonalUpdaterTests.cs

**Language:** C# | **Size:** 37.4 KB | **Lines:** 685

**Imports:**
- `System.Diagnostics`
- `System.IO.Compression`
- `System.Net`
- `System.Net.Http`
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Library`
- `QuickClip.Updates`
- `System.Reflection`

**Declarations:**

---

## tests\QuickClip.Tests\PhysicalFolderTagTests.cs

**Language:** C# | **Size:** 30.1 KB | **Lines:** 505

**Imports:**
- `System.Security.Cryptography`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\PostShareMediaStatusTests.cs

**Language:** C# | **Size:** 15.8 KB | **Lines:** 292

**Imports:**
- `System.IO.Compression`
- `System.Net`
- `System.Net.Http`
- `System.Net.Http.Headers`
- `System.Security.Cryptography`
- `System.Text.Json`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\PreferredCaptureAttemptTests.cs

**Language:** C# | **Size:** 21.0 KB | **Lines:** 494

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\PreviewMixTests.cs

**Language:** C# | **Size:** 15.3 KB | **Lines:** 322

**Imports:**
- `System.Globalization`
- `System.Text.RegularExpressions`
- `QuickClip.Media`
- `QuickClip.Mpv`
- `Xunit.Abstractions`

**Declarations:**

---

## tests\QuickClip.Tests\ProfileTests.cs

**Language:** C# | **Size:** 3.6 KB | **Lines:** 70

**Imports:**
- `QuickClip.Shell`
- `QuickClip.Updates`

**Declarations:**

---

## tests\QuickClip.Tests\ProjectMemberRecoveryTests.cs

**Language:** C# | **Size:** 10.6 KB | **Lines:** 192

**Imports:**
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\ProjectTests.cs

**Language:** C# | **Size:** 10.4 KB | **Lines:** 207

**Imports:**
- `System.Globalization`
- `System.Text.RegularExpressions`
- `QuickClip.Gallery`
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\ProjectVerifiedLoadTests.cs

**Language:** C# | **Size:** 6.9 KB | **Lines:** 122

**Imports:**
- `System.Text`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\ProjectWorkspaceTests.cs

**Language:** C# | **Size:** 14.0 KB | **Lines:** 234

**Imports:**
- `System.Security.Cryptography`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\REC01PrimaryJourneyTests.cs

**Language:** C# | **Size:** 6.9 KB | **Lines:** 116

**Imports:**
- `QuickClip.NativeUi`
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\RecordedPublicationIngestionTests.cs

**Language:** C# | **Size:** 11.3 KB | **Lines:** 172

**Imports:**
- `System.Security.Cryptography`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.NativeUi`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\RecorderServiceSettingsTests.cs

**Language:** C# | **Size:** 16.4 KB | **Lines:** 314

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\RecordingAudioMixTests.cs

**Language:** C# | **Size:** 9.9 KB | **Lines:** 193

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\RecordingDefaultsTests.cs

**Language:** C# | **Size:** 1.6 KB | **Lines:** 35

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\RecordingDimensionsTests.cs

**Language:** C# | **Size:** 4.2 KB | **Lines:** 87

**Imports:**
- `System.Windows`
- `QuickClip.Controls`
- `QuickClip.Recording`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\RecordingFeedbackReadinessTests.cs

**Language:** C# | **Size:** 4.4 KB | **Lines:** 78

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Shell`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\RecordingHotkeysTests.cs

**Language:** C# | **Size:** 11.7 KB | **Lines:** 211

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\RecordingLifecycleTests.cs

**Language:** C# | **Size:** 35.0 KB | **Lines:** 762

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Recording`
- `QuickClip.Recording.Obs`

**Declarations:**

---

## tests\QuickClip.Tests\RecordingMetadataCompatibilityTests.cs

**Language:** C# | **Size:** 11.6 KB | **Lines:** 218

**Imports:**
- `System.Runtime.InteropServices`
- `System.Text.Json`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\RecordingPreviewTests.cs

**Language:** C# | **Size:** 6.3 KB | **Lines:** 130

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\RecordingProfileSelectionTests.cs

**Language:** C# | **Size:** 7.7 KB | **Lines:** 140

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\RecordingSettingsServiceTests.cs

**Language:** C# | **Size:** 13.0 KB | **Lines:** 228

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\RecordingSettingsViewTests.cs

**Language:** C# | **Size:** 10.4 KB | **Lines:** 178

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `QuickClip.Recording`
- `QuickClip.Shell`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\RecordingStatusIconTests.cs

**Language:** C# | **Size:** 3.0 KB | **Lines:** 61

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\RecordingTests.cs

**Language:** C# | **Size:** 11.8 KB | **Lines:** 255

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\RecordingVideoOptionsTests.cs

**Language:** C# | **Size:** 5.8 KB | **Lines:** 110

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\RecycleBinTests.cs

**Language:** C# | **Size:** 3.5 KB | **Lines:** 81

**Imports:**
- `System.Text`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\ReleaseNotesTests.cs

**Language:** C# | **Size:** 4.1 KB | **Lines:** 73

**Imports:**
- `QuickClip.Updates`

**Declarations:**

---

## tests\QuickClip.Tests\RemuxResultTests.cs

**Language:** C# | **Size:** 9.6 KB | **Lines:** 194

**Imports:**
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\ReplacementRecoveryTests.cs

**Language:** C# | **Size:** 6.1 KB | **Lines:** 117

**Imports:**
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `Xunit`

**Declarations:**

---

## tests\QuickClip.Tests\ReplayAutoConsolidationTests.cs

**Language:** C# | **Size:** 69.3 KB | **Lines:** 1295

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\ReplayDiskAdmissionTests.cs

**Language:** C# | **Size:** 4.5 KB | **Lines:** 100

**Imports:**
- `QuickClip.Library`

**Declarations:**

---

## tests\QuickClip.Tests\ReplayOverlapMediaTests.cs

**Language:** C# | **Size:** 78.2 KB | **Lines:** 1268

**Imports:**
- `System.Buffers.Binary`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\ReplayOverlapSettingsTests.cs

**Language:** C# | **Size:** 2.4 KB | **Lines:** 60

**Declarations:**

---

## tests\QuickClip.Tests\ReplayOverlapTests.cs

**Language:** C# | **Size:** 8.8 KB | **Lines:** 181

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\ReplayPublicationTimingTests.cs

**Language:** C# | **Size:** 1.3 KB | **Lines:** 43

**Imports:**
- `System.Diagnostics`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\ReplayRuntimeTests.cs

**Language:** C# | **Size:** 16.2 KB | **Lines:** 345

**Imports:**
- `System.Runtime.InteropServices`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\ReplaySegmentCatalogTests.cs

**Language:** C# | **Size:** 6.0 KB | **Lines:** 143

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\ResizeContinuityOracleTests.cs

**Language:** C# | **Size:** 4.8 KB | **Lines:** 89

**Imports:**
- `System.Windows`
- `System.Windows.Interop`
- `QuickClip.NativeUi`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\SavedRecordingFoldersTests.cs

**Language:** C# | **Size:** 6.8 KB | **Lines:** 126

**Imports:**
- `System.Windows`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Views`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\SeekMarkerOverlayTests.cs

**Language:** C# | **Size:** 827 B | **Lines:** 24

**Imports:**
- `QuickClip.Controls`

**Declarations:**

---

## tests\QuickClip.Tests\SettingsExperienceTests.cs

**Language:** C# | **Size:** 5.9 KB | **Lines:** 122

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\SettingsMicrophoneCheckTests.cs

**Language:** C# | **Size:** 6.9 KB | **Lines:** 192

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Recording.CaptureEngine`

**Declarations:**

---

## tests\QuickClip.Tests\SettingsRailTests.cs

**Language:** C# | **Size:** 9.3 KB | **Lines:** 165

**Imports:**
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\ShareRetentionTests.cs

**Language:** C# | **Size:** 3.5 KB | **Lines:** 75

**Imports:**
- `System.Text.Json`
- `QuickClip.Library`
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\ShareRetryTests.cs

**Language:** C# | **Size:** 8.5 KB | **Lines:** 195

**Imports:**
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\ShareTests.cs

**Language:** C# | **Size:** 8.4 KB | **Lines:** 189

**Imports:**
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\SharedGameOwnershipTests.cs

**Language:** C# | **Size:** 6.2 KB | **Lines:** 103

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\SharedReplayCaptureAcceptanceTests.cs

**Language:** C# | **Size:** 10.7 KB | **Lines:** 196

**Imports:**
- `QuickClip.Media`
- `QuickClip.Mpv`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\SharedReplayExporterTests.cs

**Language:** C# | **Size:** 10.1 KB | **Lines:** 190

**Imports:**
- `QuickClip.Media`
- `QuickClip.Mpv`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\SharedReplayManifestTests.cs

**Language:** C# | **Size:** 9.9 KB | **Lines:** 191

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Media`
- `QuickClip.Gallery`
- `QuickClip.Library`

**Declarations:**

---

## tests\QuickClip.Tests\SharedReplayPathRaceTests.cs

**Language:** C# | **Size:** 6.4 KB | **Lines:** 135

**Imports:**
- `System.Runtime.InteropServices`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\SharedReplayPlaybackSafetyTests.cs

**Language:** C# | **Size:** 13.6 KB | **Lines:** 276

**Imports:**
- `System.Runtime.InteropServices`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Mpv`
- `QuickClip.Recording`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\SharedReplayStoreTests.cs

**Language:** C# | **Size:** 28.7 KB | **Lines:** 565

**Imports:**
- `QuickClip.Recording`
- `QuickClip.Media`
- `QuickClip.Gallery`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\SharedTimelinePlannerTests.cs

**Language:** C# | **Size:** 3.1 KB | **Lines:** 79

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\SharingProfilesTests.cs

**Language:** C# | **Size:** 6.3 KB | **Lines:** 122

**Imports:**
- `System.Globalization`

**Declarations:**

---

## tests\QuickClip.Tests\StableCaptureAdmissionTests.cs

**Language:** C# | **Size:** 637 B | **Lines:** 15

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\StandardReplayPublicationTests.cs

**Language:** C# | **Size:** 28.8 KB | **Lines:** 587

**Imports:**
- `System.Runtime.InteropServices`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\StartupTests.cs

**Language:** C# | **Size:** 3.6 KB | **Lines:** 81

**Imports:**
- `Microsoft.Win32`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\SteamManifestParserTests.cs

**Language:** C# | **Size:** 2.2 KB | **Lines:** 58

**Imports:**
- `QuickClip.Discovery`

**Declarations:**

---

## tests\QuickClip.Tests\StorageDashboardTests.cs

**Language:** C# | **Size:** 3.7 KB | **Lines:** 82

**Imports:**
- `System.Windows`
- `QuickClip.Views`

**Declarations:**

---

## tests\QuickClip.Tests\StoreDiscoveryPreferencesTests.cs

**Language:** C# | **Size:** 8.0 KB | **Lines:** 114

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `System.Security.Cryptography`

**Declarations:**

---

## tests\QuickClip.Tests\TestSetup.cs

**Language:** C# | **Size:** 931 B | **Lines:** 22

**Imports:**
- `System.Runtime.CompilerServices`

**Declarations:**

---

## tests\QuickClip.Tests\ThemeTests.cs

**Language:** C# | **Size:** 25.8 KB | **Lines:** 501

**Imports:**
- `System.Runtime.CompilerServices`
- `System.Text`
- `System.Text.Json.Nodes`
- `System.Windows`
- `System.Windows.Media`
- `QuickClip.Shell`
- `QuickClip.Themes`

**Declarations:**

---

## tests\QuickClip.Tests\ThumbnailFlightTests.cs

**Language:** C# | **Size:** 3.7 KB | **Lines:** 78

**Imports:**
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\TimelineViewportTests.cs

**Language:** C# | **Size:** 1.2 KB | **Lines:** 31

**Imports:**
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\TitleBarTests.cs

**Language:** C# | **Size:** 506 B | **Lines:** 17

**Imports:**
- `System.Windows`

**Declarations:**

---

## tests\QuickClip.Tests\UIADEditorLayoutTests.cs

**Language:** C# | **Size:** 12.1 KB | **Lines:** 213

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `QuickClip.Media`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\UpdaterTests.cs

**Language:** C# | **Size:** 10.2 KB | **Lines:** 197

**Imports:**
- `System.Diagnostics`
- `QuickClip.Updates`

**Declarations:**

---

## tests\QuickClip.Tests\UtilityRecordingPolicyTests.cs

**Language:** C# | **Size:** 6.5 KB | **Lines:** 125

**Imports:**
- `QuickClip`
- `QuickClip.Discovery`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\V22DesktopContractTests.cs

**Language:** C# | **Size:** 20.9 KB | **Lines:** 359

**Imports:**
- `QuickClip.Discovery`
- `QuickClip.Recording`
- `QuickClip.Recording.Obs`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\V22GalleryReturnTests.cs

**Language:** C# | **Size:** 4.2 KB | **Lines:** 84

**Imports:**
- `System.Reflection`
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Media`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\V22MediaMetadataTests.cs

**Language:** C# | **Size:** 1.6 KB | **Lines:** 38

**Imports:**
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\V22RecorderAuditTests.cs

**Language:** C# | **Size:** 6.4 KB | **Lines:** 141

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Controls.Primitives`
- `System.Windows.Threading`
- `QuickClip.NativeUi`
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\V22TimelineContractTests.cs

**Language:** C# | **Size:** 30.3 KB | **Lines:** 537

**Imports:**
- `System.Windows`
- `System.Windows.Automation`
- `System.Windows.Controls`
- `System.Windows.Input`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Media`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\VerifiedWaveformCacheTests.cs

**Language:** C# | **Size:** 6.7 KB | **Lines:** 118

**Imports:**
- `System.Diagnostics`
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\VideoBenchmarkTests.cs

**Language:** C# | **Size:** 1.4 KB | **Lines:** 34

**Imports:**
- `QuickClip.Recording`

**Declarations:**

---

## tests\QuickClip.Tests\VoiceClippingTests.cs

**Language:** C# | **Size:** 19.2 KB | **Lines:** 482

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `QuickClip.Recording`
- `QuickClip.Recording.Voice`
- `Xunit.Abstractions`

**Declarations:**

---

## tests\QuickClip.Tests\VoiceFixtureTests.cs

**Language:** C# | **Size:** 24.8 KB | **Lines:** 522

**Imports:**
- `System.Security.Cryptography`
- `QuickClip.Recording.Voice`

**Declarations:**

---

## tests\QuickClip.Tests\VoiceModelPackagingTests.cs

**Language:** C# | **Size:** 7.2 KB | **Lines:** 164

**Imports:**
- `System.Security.Cryptography`
- `System.Xml.Linq`
- `QuickClip.Recording.Voice`

**Declarations:**

---

## tests\QuickClip.Tests\VoicePreferencesTests.cs

**Language:** C# | **Size:** 12.1 KB | **Lines:** 265

**Imports:**
- `System.Text.Json`
- `QuickClip.Recording.Voice`

**Declarations:**

---

## tests\QuickClip.Tests\VoiceTriggerTests.cs

**Language:** C# | **Size:** 2.5 KB | **Lines:** 76

**Imports:**
- `QuickClip.Recording.Voice`

**Declarations:**

---

## tests\QuickClip.Tests\VoiceUnitTests.cs

**Language:** C# | **Size:** 14.2 KB | **Lines:** 350

**Imports:**
- `System.Security.Cryptography`
- `QuickClip.Recording.Voice`

**Declarations:**

---

## tests\QuickClip.Tests\Wave4SettingsTests.cs

**Language:** C# | **Size:** 1.7 KB | **Lines:** 36

**Imports:**
- `QuickClip.Library`
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\WaveBContinuityFixture.cs

**Language:** C# | **Size:** 15.1 KB | **Lines:** 297

**Imports:**
- `System.Globalization`
- `System.Text.Json`

**Declarations:**

---

## tests\QuickClip.Tests\WaveBContinuityFixtureTests.cs

**Language:** C# | **Size:** 6.2 KB | **Lines:** 128

**Imports:**
- `System.Globalization`
- `System.Text.Json`
- `QuickClip.Tests.WaveBContinuityFixture`

**Declarations:**

---

## tests\QuickClip.Tests\WaveformBinsTests.cs

**Language:** C# | **Size:** 1.2 KB | **Lines:** 28

**Imports:**
- `QuickClip.NativeUi`

**Declarations:**

---

## tests\QuickClip.Tests\WaveformLaneTests.cs

**Language:** C# | **Size:** 2.2 KB | **Lines:** 56

**Imports:**
- `System.Threading`
- `System.Windows`
- `System.Windows.Controls`
- `QuickClip.Controls`

**Declarations:**

---

## tests\QuickClip.Tests\WaveformProcessLifetimeTests.cs

**Language:** C# | **Size:** 4.1 KB | **Lines:** 108

**Imports:**
- `System.Diagnostics`
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\WebBridgeTests.cs

**Language:** C# | **Size:** 62.6 KB | **Lines:** 1333

**Imports:**
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Web`
- `Xunit`

**Declarations:**

---

## tests\QuickClip.Tests\WebEditorExportTests.cs

**Language:** C# | **Size:** 116.1 KB | **Lines:** 1716

**Imports:**
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\WebLibraryAnnotationsTests.cs

**Language:** C# | **Size:** 9.4 KB | **Lines:** 144

**Imports:**
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\WebLibraryImportTests.cs

**Language:** C# | **Size:** 6.6 KB | **Lines:** 145

**Imports:**
- `QuickClip.Media`
- `QuickClip.Web`
- `Xunit`

**Declarations:**

---

## tests\QuickClip.Tests\WebNativePlaybackMediaTests.cs

**Language:** C# | **Size:** 16.9 KB | **Lines:** 285

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Mpv`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\WebSettingsServiceTests.cs

**Language:** C# | **Size:** 1.8 KB | **Lines:** 38

**Imports:**
- `System.Text.Json`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\WebThumbnailTests.cs

**Language:** C# | **Size:** 11.7 KB | **Lines:** 214

**Imports:**
- `QuickClip.Gallery`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Web`

**Declarations:**

---

## tests\QuickClip.Tests\WebmOverlayAnimationTests.cs

**Language:** C# | **Size:** 3.9 KB | **Lines:** 79

**Imports:**
- `System.Windows.Media`
- `System.Windows.Media.Imaging`
- `QuickClip.Shell`

**Declarations:**

---

## tests\QuickClip.Tests\X7EditorSoundStagingTests.cs

**Language:** C# | **Size:** 26.2 KB | **Lines:** 420

**Imports:**
- `System.Diagnostics`
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Gallery`
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\XGeneratedHardwareBenchmarkTests.cs

**Language:** C# | **Size:** 15.3 KB | **Lines:** 187

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Recording.Obs`
- `MuninnE2E`

**Declarations:**

---

## tests\QuickClip.Tests\XiGalleryIdentityArtworkTests.cs

**Language:** C# | **Size:** 1.8 KB | **Lines:** 44

**Imports:**
- `QuickClip.NativeUi`
- `System.Windows`
- `System.Windows.Media`
- `System.Windows.Media.Imaging`

**Declarations:**

---

## tests\QuickClip.Tests\XiGodotMatrixTests.cs

**Language:** C# | **Size:** 17.4 KB | **Lines:** 223

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Recording.Obs`
- `MuninnE2E`

**Declarations:**

---

## tests\QuickClip.Tests\XiGodotNativeTimingTests.cs

**Language:** C# | **Size:** 14.5 KB | **Lines:** 199

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Recording.Obs`
- `MuninnE2E`

**Declarations:**

---

## tests\QuickClip.Tests\XiHookStockReference.cs

**Language:** C# | **Size:** 9.2 KB | **Lines:** 121

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text`
- `System.Text.Json`
- `System.Text.Json.Nodes`
- `QuickClip.Media`

**Declarations:**

---

## tests\QuickClip.Tests\XiLiveAvSyncTests.cs

**Language:** C# | **Size:** 31.2 KB | **Lines:** 455

**Imports:**
- `System.Diagnostics`
- `System.Globalization`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text.Json`
- `System.Text.Json.Serialization`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Recording.Obs`

**Declarations:**

---

## tests\QuickClip.Tests\XiObsHookFocusTests.cs

**Language:** C# | **Size:** 26.2 KB | **Lines:** 339

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Recording.Obs`
- `MuninnE2E`

**Declarations:**

---

## tests\QuickClip.Tests\XiStockObsReference.cs

**Language:** C# | **Size:** 9.5 KB | **Lines:** 127

**Imports:**
- `System.Diagnostics`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text`
- `System.Text.Json`
- `System.Text.Json.Nodes`
- `QuickClip.Media`

**Declarations:**

---

## tools\native-e2e\AcceptanceScenarios.cs

**Language:** C# | **Size:** 7.2 KB | **Lines:** 110

**Imports:**
- `System.Diagnostics`
- `System.IO`
- `System.Text.Json`

**Declarations:**

---

## tools\native-e2e\C18ServiceRunner.cs

**Language:** C# | **Size:** 2.6 KB | **Lines:** 43

**Imports:**
- `System.Diagnostics`
- `System.IO`
- `System.Security.Cryptography`
- `System.Text`

**Declarations:**

---

## tools\native-e2e\CandidatePin.cs

**Language:** C# | **Size:** 2.8 KB | **Lines:** 47

**Imports:**
- `System.IO`
- `System.Text.Json`
- `System.Text.RegularExpressions`

**Declarations:**

---

## tools\native-e2e\CapturedClipProbe.cs

**Language:** C# | **Size:** 3.8 KB | **Lines:** 52

**Imports:**
- `System.Globalization`
- `System.IO`
- `System.Text.Json`

**Declarations:**

---

## tools\native-e2e\ConcurrentProbe.cs

**Language:** C# | **Size:** 4.2 KB | **Lines:** 59

**Imports:**
- `System.Diagnostics`
- `System.IO`
- `System.Text.Json`
- `FlaUI.Core.AutomationElements`

**Declarations:**

---

## tools\native-e2e\EditorV3Probe.cs

**Language:** C# | **Size:** 8.4 KB | **Lines:** 116

**Imports:**
- `System.Diagnostics`
- `System.IO`
- `System.Text.Json`
- `FlaUI.Core.Definitions`

**Declarations:**

---

## tools\native-e2e\Framework.cs

**Language:** C# | **Size:** 42.9 KB | **Lines:** 604

**Imports:**
- `System`
- `System.Diagnostics`
- `System.IO`
- `System.Linq`
- `System.Security.Cryptography`
- `System.Text.Json`
- `System.Text.RegularExpressions`
- `System.Runtime.InteropServices`
- `FlaUI.Core.AutomationElements`
- `FlaUI.Core.Definitions`
- *... and 1 more imports*

**Declarations:**

---

## tools\native-e2e\LibraryHandsOnProbe.cs

**Language:** C# | **Size:** 21.7 KB | **Lines:** 298

**Imports:**
- `System.Diagnostics`
- `System.IO`
- `System.Text.Json`

**Declarations:**

---

## tools\native-e2e\OwnedGpuTrace.cs

**Language:** C# | **Size:** 3.5 KB | **Lines:** 61

**Imports:**
- `System.Runtime.InteropServices`

**Declarations:**

---

## tools\native-e2e\OwnedWindowCaptureAdapter.cs

**Language:** C# | **Size:** 12.0 KB | **Lines:** 234

**Imports:**
- `System.Diagnostics`
- `System.IO`
- `System.Runtime.InteropServices`
- `System.Text`
- `QuickClip`
- `QuickClip.Recording`

**Declarations:**

---

## tools\native-e2e\OwnedWindowCaptureAdapter.md

**Language:** Markdown | **Size:** 3.9 KB | **Lines:** 66

**Declarations:**

---

## tools\native-e2e\OwnedWindowCaptureAdapterLifetime.cs

**Language:** C# | **Size:** 1.3 KB | **Lines:** 44

**Declarations:**

---

## tools\native-e2e\OwnedWindowCaptureAdapterTests.cs

**Language:** C# | **Size:** 5.4 KB | **Lines:** 124

**Imports:**
- `System.IO`

**Declarations:**

---

## tools\native-e2e\PerformanceProbe.cs

**Language:** C# | **Size:** 10.6 KB | **Lines:** 180

**Imports:**
- `System.Diagnostics`
- `System.IO`

**Declarations:**

---

## tools\native-e2e\ProcessTrace.cs

**Language:** C# | **Size:** 3.5 KB | **Lines:** 66

**Imports:**
- `System.Diagnostics`
- `System.IO`
- `System.Text.Json`

**Declarations:**

---

## tools\native-e2e\Program.cs

**Language:** C# | **Size:** 15.0 KB | **Lines:** 191

**Imports:**
- `System.Diagnostics`
- `System.IO`
- `System.Windows`
- `System.Windows.Controls`
- `System.Windows.Automation`
- `System.Windows.Interop`
- `MuninnE2E`

**Declarations:**

---

## tools\native-e2e\QuietBenchmark.cs

**Language:** C# | **Size:** 12.6 KB | **Lines:** 236

**Imports:**
- `System.Diagnostics`
- `System.IO`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text`
- `System.Text.Json`

**Declarations:**

---

## tools\native-e2e\README-ACCEPTANCE.md

**Language:** Markdown | **Size:** 18.9 KB | **Lines:** 241

**Declarations:**

---

## tools\native-e2e\README-RELEASE-PACKAGE-AUDIT.md

**Language:** Markdown | **Size:** 10.7 KB | **Lines:** 171

**Declarations:**

---

## tools\native-e2e\RequirementProbes.cs

**Language:** C# | **Size:** 10.5 KB | **Lines:** 158

**Imports:**
- `System.IO`
- `System.Text.Json`
- `FlaUI.Core.AutomationElements`
- `FlaUI.Core.Definitions`

**Declarations:**

---

## tools\native-e2e\RuntimeAdmission.cs

**Language:** C# | **Size:** 17.2 KB | **Lines:** 268

**Imports:**
- `System.Diagnostics`
- `System.IO`
- `System.Runtime.InteropServices`
- `System.Security.Cryptography`
- `System.Text`
- `System.Text.Json`

**Declarations:**

---

## tools\native-e2e\SemanticAgentPlan.cs

**Language:** C# | **Size:** 9.0 KB | **Lines:** 136

**Imports:**
- `System.IO`
- `System.Text.Json`
- `System.Text.RegularExpressions`
- `FlaUI.Core.AutomationElements`

**Declarations:**

---

## tools\native-e2e\SettingsAcceptance.cs

**Language:** C# | **Size:** 13.6 KB | **Lines:** 236

**Imports:**
- `System.IO`
- `System.Text.Json`
- `FlaUI.Core.AutomationElements`
- `FlaUI.Core.Definitions`

**Declarations:**

---

## tools\native-e2e\SyntheticCaptureFixture.cs

**Language:** C# | **Size:** 9.7 KB | **Lines:** 181

**Imports:**
- `System.IO`
- `System.Windows`
- `System.Windows.Media`

**Declarations:**

---

## tools\native-e2e\acceptance_registry.json

**Language:** JSON | **Size:** 54.9 KB | **Lines:** 1906

**Declarations:**

---

## tools\native-e2e\audit_skips.py

**Language:** Python | **Size:** 13.7 KB | **Lines:** 165

**Imports:**
- `import argparse, collections, json, re, subprocess`
- `from pathlib import Path`
- `import candidate_pin as pin`

**Declarations:**

---

## tools\native-e2e\c18-harness\Program.cs

**Language:** C# | **Size:** 21.3 KB | **Lines:** 260

**Imports:**
- `System.IO`
- `System.Security.Cryptography`
- `System.Text.Json`
- `QuickClip`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`

**Declarations:**

---

## tools\native-e2e\c18-harness\ServiceCases.cs

**Language:** C# | **Size:** 11.8 KB | **Lines:** 160

**Imports:**
- `System.IO`
- `System.Runtime.InteropServices`
- `QuickClip`
- `QuickClip.Gallery`
- `QuickClip.Library`
- `QuickClip.Media`
- `QuickClip.Recording`
- `QuickClip.Web`

**Declarations:**

---

## tools\native-e2e\candidate-default.json

**Language:** JSON | **Size:** 322 B | **Lines:** 7

**Declarations:**

---

## tools\native-e2e\candidate_pin.py

**Language:** Python | **Size:** 2.8 KB | **Lines:** 53

**Imports:**
- `import hashlib,json,os,re,subprocess`
- `from pathlib import Path`

**Declarations:**

---

## tools\native-e2e\hands_on_registry.json

**Language:** JSON | **Size:** 22.2 KB | **Lines:** 754

**Declarations:**

---

## tools\native-e2e\inspect_capture_trace.py

**Language:** Python | **Size:** 5.2 KB | **Lines:** 107

**Imports:**
- `import argparse`
- `import json`
- `import math`
- `from collections import defaultdict`
- `from pathlib import Path`

**Declarations:**

---

## tools\native-e2e\motion_media_oracle.py

**Language:** Python | **Size:** 10.0 KB | **Lines:** 135

**Imports:**
- `import hashlib,json,math,re,subprocess`
- `from pathlib import Path`
- `import candidate_pin as pin`
- `from verify_library_h5 import require,load`

**Declarations:**

---

## tools\native-e2e\owner_coverage.py

**Language:** Python | **Size:** 13.3 KB | **Lines:** 118

**Imports:**
- `import argparse, json, re, hashlib`
- `from pathlib import Path`

**Declarations:**

---

## tools\native-e2e\package_candidate.py

**Language:** Python | **Size:** 4.3 KB | **Lines:** 56

**Imports:**
- `import argparse,json,shutil,subprocess`
- `from pathlib import Path`
- `import candidate_pin as pins`
- `from package_containment import OLD,LAUNCHER,inventory,require,sha`

**Declarations:**

---

## tools\native-e2e\package_containment.py

**Language:** Python | **Size:** 4.0 KB | **Lines:** 58

**Imports:**
- `import hashlib,json,shutil,subprocess`
- `from pathlib import Path`

**Declarations:**

---

## tools\native-e2e\package_overlay.py

**Language:** Python | **Size:** 11.9 KB | **Lines:** 167

**Imports:**
- `import argparse,collections,json,os,re,shutil,subprocess`
- `from pathlib import Path`
- `from candidate_pin import ROOT,EVIDENCE,active_checkout,contained`
- `from package_containment import require,sha,inventory`

**Declarations:**

---

## tools\native-e2e\packages.lock.json

**Language:** JSON | **Size:** 1.2 KB | **Lines:** 35

**Declarations:**

---

## tools\native-e2e\performance_report.py

**Language:** Python | **Size:** 15.4 KB | **Lines:** 242

**Imports:**
- `import argparse,json,statistics as st,re,math`
- `from datetime import datetime`
- `from pathlib import Path`
- `import candidate_pin as pin`
- `import verify_probes`

**Declarations:**

---

## tools\native-e2e\quiet-tests\Program.cs

**Language:** C# | **Size:** 7.1 KB | **Lines:** 104

**Imports:**
- `System.Diagnostics`
- `System.Security.Cryptography`
- `System.Text`
- `MuninnE2E`

**Declarations:**

---

## tools\native-e2e\quiet-tests\README.md

**Language:** Markdown | **Size:** 2.7 KB | **Lines:** 11

**Declarations:**

---

## tools\native-e2e\reconcile_acceptance.py

**Language:** Python | **Size:** 11.3 KB | **Lines:** 158

**Imports:**
- `import argparse, collections, json, re`
- `from pathlib import Path`
- `import candidate_pin`
- `import owner_coverage`
- `import verify_probes`

**Declarations:**

---

## tools\native-e2e\release_package_audit.py

**Language:** Python | **Size:** 26.8 KB | **Lines:** 526

**Imports:**
- `import argparse`
- `import hashlib`
- `import json`
- `import os`
- `import re`
- `import stat`
- `import sys`
- `import zipfile`
- `from pathlib import Path`

**Declarations:**

---

## tools\native-e2e\reviewed_candidate.py

**Language:** Python | **Size:** 4.6 KB | **Lines:** 76

**Imports:**
- `import re, subprocess, hashlib, json`
- `from pathlib import Path`
- `import candidate_pin as pin`
- `import audit_skips`

**Declarations:**

---

## tools\native-e2e\run_c18_services.py

**Language:** Python | **Size:** 7.6 KB | **Lines:** 107

**Imports:**
- `import argparse,json,os,shutil,subprocess,sys,time,uuid`
- `from pathlib import Path`
- `import psutil`
- `import candidate_pin as pin`
- `import reviewed_candidate as review`
- `from verify_library_h5 import require,load`

**Declarations:**

---

## tools\native-e2e\run_e2e.py

**Language:** Python | **Size:** 12.2 KB | **Lines:** 169

**Imports:**
- `import argparse, pathlib, sys, os, subprocess, json, psutil`
- `import verify_backend as backend`
- `import candidate_pin, reviewed_candidate`
- `from verify_backend import profile_paths`

**Declarations:**

---

## tools\native-e2e\stage_matched_fixture.py

**Language:** Python | **Size:** 13.9 KB | **Lines:** 335

**Imports:**
- `import argparse`
- `import contextlib`
- `import ctypes as C`
- `from ctypes import wintypes as W`
- `from datetime import datetime, timezone`
- `import hashlib`
- `import json`
- `import msvcrt`
- `import os`
- `from pathlib import Path`
- *... and 4 more imports*

**Declarations:**

---

## tools\native-e2e\test_acceptance_registry.py

**Language:** Python | **Size:** 13.2 KB | **Lines:** 203

**Imports:**
- `import ast,json,re,unittest`
- `from pathlib import Path`
- `import audit_skips as skips`
- `import owner_coverage as coverage`
- `import reconcile_acceptance as reconcile`

**Declarations:**

---

## tools\native-e2e\test_capture_trace_coverage.py

**Language:** Python | **Size:** 3.1 KB | **Lines:** 62

**Imports:**
- `import copy`
- `import unittest`
- `from inspect_capture_trace import CONFIG, audit`

**Declarations:**

---

## tools\native-e2e\test_hands_on_contracts.py

**Language:** Python | **Size:** 7.3 KB | **Lines:** 121

**Imports:**
- `import copy,json,tempfile,unittest`
- `from pathlib import Path`
- `from unittest.mock import patch`
- `import candidate_pin as pin`
- `import owner_coverage as coverage`
- `import reviewed_candidate as review`
- `import verify_offscreen_h5 as motion`
- `import verify_library_h5 as library`

**Declarations:**

---

## tools\native-e2e\test_matched_fixture.py

**Language:** Python | **Size:** 8.6 KB | **Lines:** 207

**Imports:**
- `import contextlib`
- `import hashlib`
- `import os`
- `from pathlib import Path`
- `import shutil`
- `import subprocess`
- `import tempfile`
- `import unittest`
- `import stage_matched_fixture as s`

**Declarations:**

---

## tools\native-e2e\test_overlay_package.py

**Language:** Python | **Size:** 3.6 KB | **Lines:** 68

**Imports:**
- `import re, sys, tempfile, unittest`
- `from pathlib import Path`
- `from unittest import mock`
- `import candidate_pin as pin`
- `import package_overlay as overlay`
- `import reviewed_candidate`

**Declarations:**

---

## tools\native-e2e\test_parallel_contracts.py

**Language:** Python | **Size:** 2.5 KB | **Lines:** 43

**Imports:**
- `import copy,unittest`
- `from unittest.mock import patch`
- `import verify_concurrent as v`

**Declarations:**

---

## tools\native-e2e\test_performance_resources.py

**Language:** Python | **Size:** 4.3 KB | **Lines:** 106

**Imports:**
- `import copy`
- `import unittest`
- `from datetime import datetime, timedelta, timezone`
- `from performance_report import validate_resource_samples, fixture_signature`

**Declarations:**

---

## tools\native-e2e\test_qa_contracts.py

**Language:** Python | **Size:** 4.6 KB | **Lines:** 84

**Imports:**
- `import json, tempfile, unittest`
- `from pathlib import Path`
- `import candidate_pin as pin`
- `import owner_coverage as coverage`
- `import verify_backend as backend`

**Declarations:**

---

## tools\native-e2e\test_quiet_benchmark.py

**Language:** Python | **Size:** 4.6 KB | **Lines:** 84

**Imports:**
- `import copy`
- `import json`
- `import tempfile`
- `import unittest`
- `from datetime import datetime, timedelta, timezone`
- `from pathlib import Path`
- `import candidate_pin as pin`
- `from performance_report import quiet_evidence`

**Declarations:**

---

## tools\native-e2e\test_recording_pattern.py

**Language:** Python | **Size:** 18.8 KB | **Lines:** 296

**Imports:**
- `import argparse, copy, json, math, subprocess, unittest`
- `from pathlib import Path`
- `import numpy as np`
- `import verify_recording_pattern as v`
- `import candidate_pin as pin`

**Declarations:**

---

## tools\native-e2e\test_release_package_audit.py

**Language:** Python | **Size:** 25.4 KB | **Lines:** 535

**Imports:**
- `import json`
- `import os`
- `from pathlib import Path`
- `import shutil`
- `import stat`
- `import subprocess`
- `import sys`
- `import tempfile`
- `import unittest`
- `import warnings`
- *... and 2 more imports*

**Declarations:**

---

## tools\native-e2e\test_reviewed_regression.py

**Language:** Python | **Size:** 3.3 KB | **Lines:** 64

**Imports:**
- `import copy`
- `import unittest`
- `from unittest.mock import patch`
- `import candidate_pin as pin`
- `import reviewed_candidate as review`
- `import json`

**Declarations:**

---

## tools\native-e2e\test_update_preview_contract.py

**Language:** Python | **Size:** 3.9 KB | **Lines:** 85

**Imports:**
- `import copy`
- `import unittest`
- `from verify_probes import verify_update_preview, UPDATE_CASE, UPDATE_REASON, UPDATE_SCOPE`

**Declarations:**

---

## tools\native-e2e\test_wave9_c18_contracts.py

**Language:** Python | **Size:** 2.7 KB | **Lines:** 49

**Imports:**
- `import unittest`
- `from pathlib import Path`
- `from unittest.mock import patch`
- `import candidate_pin as pin`
- `import verify_c18_services as oracle`
- `import reviewed_candidate as review`

**Declarations:**

---

## tools\native-e2e\test_wave9_media_contracts.py

**Language:** Python | **Size:** 19.0 KB | **Lines:** 309

**Imports:**
- `import copy,json,tempfile,unittest,subprocess,sqlite3`
- `from contextlib import closing`
- `from pathlib import Path`
- `import candidate_pin as pin`
- `import motion_media_oracle as m`
- `import verify_offscreen_h5 as v`
- `import reviewed_candidate as review`
- `from test_hands_on_contracts import motion_fixture`

**Declarations:**

---

## tools\native-e2e\verify_backend.py

**Language:** Python | **Size:** 8.8 KB | **Lines:** 134

**Imports:**
- `import argparse, hashlib, json, pathlib, re, sqlite3, subprocess, sys, time`
- `import candidate_pin`

**Declarations:**

---

## tools\native-e2e\verify_c18_services.py

**Language:** Python | **Size:** 28.0 KB | **Lines:** 361

**Imports:**
- `import argparse,json,sqlite3,subprocess,math,struct,re,hashlib`
- `from pathlib import Path`
- `import candidate_pin as pin`
- `import reviewed_candidate as reviewed`
- `from verify_library_h5 import require,load`
- `from motion_media_oracle import source_pts,decode_frame,mae`
- `from run_c18_services import DONOR,DONOR_SHA,inventory`

**Declarations:**

---

## tools\native-e2e\verify_concurrent.py

**Language:** Python | **Size:** 8.8 KB | **Lines:** 108

**Imports:**
- `import argparse,json,sqlite3,subprocess`
- `from datetime import datetime`
- `from pathlib import Path`
- `import candidate_pin as pin`
- `import verify_backend as backend`
- `import verify_probes`

**Declarations:**

---

## tools\native-e2e\verify_editor_v3.py

**Language:** Python | **Size:** 7.5 KB | **Lines:** 103

**Imports:**
- `import array, json, math, re, sqlite3, subprocess`
- `from pathlib import Path`
- `import candidate_pin as pin`
- `import verify_backend as backend`

**Declarations:**

---

## tools\native-e2e\verify_library_h5.py

**Language:** Python | **Size:** 13.1 KB | **Lines:** 168

**Imports:**
- `import argparse,json,sqlite3`
- `from pathlib import Path`
- `import candidate_pin as pin`
- `import reviewed_candidate as reviewed`
- `import verify_backend as backend`

**Declarations:**

---

## tools\native-e2e\verify_offscreen_h5.py

**Language:** Python | **Size:** 24.6 KB | **Lines:** 342

**Imports:**
- `import argparse,json,math,re,subprocess,hashlib,sqlite3`
- `from contextlib import closing`
- `from pathlib import Path`
- `import candidate_pin as pin`
- `import verify_backend as backend`
- `from verify_library_h5 import envelope,require,load`
- `from motion_media_oracle import source_pts,verify_frame_files,decoder_crop,retained_output,verify_retained_media,probe,geometry`

**Declarations:**

---

## tools\native-e2e\verify_probes.py

**Language:** Python | **Size:** 11.7 KB | **Lines:** 153

**Imports:**
- `import argparse,json,sqlite3`
- `from pathlib import Path`
- `import candidate_pin as pin`
- `import verify_backend as backend`

**Declarations:**

---

## tools\native-e2e\verify_recording_pattern.py

**Language:** Python | **Size:** 35.8 KB | **Lines:** 561

**Imports:**
- `import argparse, hashlib, json, math, re, subprocess, wave`
- `from fractions import Fraction`
- `from pathlib import Path`
- `import cv2`
- `import numpy as np`
- `import verify_backend as backend`
- `import candidate_pin as pin`

**Declarations:**

---

## tools\native-e2e\verify_visible_video.py

**Language:** Python | **Size:** 3.6 KB | **Lines:** 71

**Imports:**
- `import argparse, hashlib, json, pathlib, subprocess, sys`
- `import cv2`
- `import numpy as np`
- `import verify_backend as backend`

**Declarations:**

---

## tools\recording-qualification\capture_session_contract.py

**Language:** Python | **Size:** 51.9 KB | **Lines:** 831

**Imports:**
- `from dataclasses import dataclass`
- `from pathlib import Path`
- `import hashlib`
- `import re`
- `import stat`
- `from typing import Callable, ContextManager, Protocol`

**Declarations:**

---

## tools\recording-qualification\test_capture_session_contract.py

**Language:** Python | **Size:** 33.3 KB | **Lines:** 491

**Imports:**
- `import contextlib`
- `import tempfile`
- `import unittest`
- `from pathlib import Path`
- `from dataclasses import replace`
- `from capture_session_contract import Plan, Route, Ready, Receipt, digest, supervise`

**Declarations:**


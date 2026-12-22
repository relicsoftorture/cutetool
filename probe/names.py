import glob,os,re,sys,json
def load(ps):
    d={}
    for p in ps:
        for f in glob.glob(p,recursive=True):
            try: d[os.path.basename(f).lower()]=open(f,'rb').read()
            except Exception as e: print('skip',f,e)
    return d
def find(names,blobs):
    low={k:v.lower() for k,v in blobs.items()}
    for n in names:
        hit=[]
        for b,v in low.items():
            a=n.lower().encode(); u=n.lower().encode('utf-16le')
            # whole-name match only
            def whole(x,w):
                i=v.find(x)
                while i>=0:
                    s=1 if w==1 else 2
                    pre=v[i-s:i] if i>=s else b'\0'; post=v[i+len(x):i+len(x)+s]
                    ok=lambda c: not c or not (chr(c[0]).isalnum() or c[0]==95) or (s==2 and len(c)>1 and c[1]!=0)
                    if ok(pre) and ok(post): return True
                    i=v.find(x,i+1)
                return False
            if whole(u,2): hit.append(b+'(W)')
            elif whole(a,1): hit.append(b+'(A)')
        print(f"NAME {n:45} {'FOUND '+', '.join(hit) if hit else 'absent'}")
s=os.environ.get('SystemRoot','')+r'\System32'
if sys.argv[1]=='win':
    k=load([s+r'\ntoskrnl.exe',s+r'\securekernel.exe',s+r'\hal.dll',s+r'\kernelbase.dll',s+r'\ntdll.dll',s+r'\win32k.sys',s+r'\win32kbase.sys',s+r'\win32kfull.sys',s+r'\smss.exe',s+r'\winload.exe',s+r'\umpo.dll'])
    g=load([s+r'\drivers\dxgkrnl.sys',s+r'\drivers\dxgmms1.sys',s+r'\drivers\dxgmms2.sys',s+r'\dwmcore.dll',s+r'\dwm.exe',s+r'\udwm.dll',s+r'\dxgi.dll',s+r'\d3d11.dll',s+r'\d3d12core.dll',s+r'\win32kbase.sys',s+r'\win32kfull.sys',s+r'\drivers\watchdog.sys'])
    o=load([s+r'\drivers\mmcss.sys',s+r'\drivers\usbhub3.sys',s+r'\drivers\usbhub.sys',s+r'\drivers\usbxhci.sys',s+r'\drivers\usbccgp.sys',s+r'\drivers\ucx01000.sys',s+r'\drivers\usbport.sys',s+r'\drivers\stornvme.sys',s+r'\drivers\storport.sys',s+r'\drivers\ndis.sys',s+r'\drivers\tcpip.sys',s+r'\drivers\pacer.sys',s+r'\drivers\pci.sys',s+r'\drivers\acpi.sys',s+r'\drivers\intelppm.sys'])
    print({x:len(v) for x,v in {**k,**g,**o}.items()})
    print('### kernel'); find("Win32PrioritySeparation DisablePagingExecutive DisablePageCombining TrackLockedPages MoveImages SerializeTimerExpiration EnablePerCpuClockTickScheduling TimerCheckFlags InterruptSteeringFlags ForceParkingRequested CacheAwareScheduling AlwaysTrackIoBoosting ForceBugcheckForDpcWatchdog MaximumSharedReadyQueueSize GlobalTimerResolutionRequests DisableLowQosTimerResolution ThreadDpcEnable ReservedCpuSets DpcWatchdogProfileOffset ForceEnableMutantAutoboost SkipTickOverride IdleScanInterval WatchdogResumeTimeout EnergyEstimationEnabled EventProcessorEnabled DeepIoCoalescingEnabled HeteroMultiClassParkingEnabled CoalescingFlushInterval CoalescingTimerInterval MSDisabled IdleProcessorsRequireQosManagement DisableInboxPepGeneratedConstraints Class1InitialUnparkCount DisableVsyncLatencyUpdate EnableInputSuppression IpiLastClockOwnerDisable PerfCheckTimerImplementation TimerRebaseThresholdOnDripsExit DisableIdleStatesAtBoot PerfCalculateActualUtilization HighPerfSoftParkLatency LatencyToleranceDefault LatencyToleranceVSyncEnabled LatencyToleranceIdleResiliency LatencyToleranceSoftParked LatencyToleranceParked AlwaysComputeQosHints AllowSystemRequiredPowerRequests PowerThrottlingOff PlatformAoAcOverride SleepStudyDisabled EmiPollingInterval ThermalTelemetryVerbosity DisableTsx MitigationOptions FeatureSettingsOverride DistributeTimers DisableDynamicTick EnforceAusterityMode PmiPollingInterval LidReliabilityState SleepReliabilityDetailedDiagnostics".split(),k)
    print('### graphics'); find("HwSchMode HwSchTreatExperimentalAsStable EnableContextDelay EnablePreemption TdrDelay TdrDdiDelay TdrLevel EnableRuntimePowerManagement MiracastForceDisable PlatformSupportMiracast DisableProjectedShadowsRendering OverlayTestMode OverlayMinFPS DwmInputUsesIoCompletionPort UseDMAForScreenCapture DisableOverlays VsyncIdleTimeout EnableAeroPeek AlwaysHibernateThumbnails DpiMapIommuContiguous MonitorLatencyTolerance MonitorRefreshLatencyTolerance".split(),g)
    print('### other'); find("SystemResponsiveness NoLazyMode NetworkThrottlingIndex AlwaysOn LazyModeTimeout DisableHCS0Idle Allow64KLowOrFullSpeedControlTransfers DisableSelectiveSuspend D3ColdSupported DisableLPM DisableSelectiveSuspendUI EnhancedPowerManagementEnabled IdlePowerMode DisableDSTThrottle StorageD3InModernStandby TelemetryErrorDataEnabled TcpAckFrequency TcpDelAckTicks TCPNoDelay TrackNblOwner DefaultPnPCapabilities NonBestEffortLimit MaxUserPort TcpTimedWaitDelay RssBaseCpu MaxNumRssCpus InterruptModeration".split(),o)
else:
    n=load(['nv/Display.Driver/nvlddmkm.sys','nvs/*nvlddmkm*'])
    print({x:len(v) for x,v in n.items()})
    find("RmGpsPsEnablePerCpuCoreDpc ComputePreemption DisableWriteCombining DisplayPowerSaving PowerSaverHsyncOn EnableTiledDisplay DmaRemappingCompatible AdaptiveShadingLevel DisablePreemption DisableCudaContextPreemption EnableCEPreemption DisablePreemptionOnS3S4 EnableMidGfxPreemption EnableMidGfxPreemptionVGPU EnableMidBufferPreemptionForHighTdrTimeout EnableMidBufferPreemption EnableAsyncMidBufferPreemption EnableRID44231 EnableRID64640 EnableRID66610 SendTelemetryData LogErrorEntries LogWarningEntries DisableDynamicPstate AllowDeepCStates RmDisableHdcp22 RMHdcpKeyglobZero PerfLevelSrc PowerMizerEnable HwSchMode RMHdcpKeyGlobZero NVreg_EnableMSI RmMsiSupport".split(),n)

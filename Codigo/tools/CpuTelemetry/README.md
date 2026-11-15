# CPU telemetry dependency
LibreHardwareMonitorLib 0.9.6, unmodified from its official .NET 10 release. CPU-only use inside the existing SYSTEM broker. The application and relay helper remain asInvoker; the relay accepts only read requests and cannot select a path, module, CPU register or driver operation. No GPU changes. VENDOR.json pins binaries and licenses; build_controller_payload verifies them.

PawnIO 2.2.0 official signed edition: installation-time opt-in only. setup-cpu-temperature.ps1 validates SHA-256, Authenticode and actual driver state, is idempotent, accepts reboot-required without rebooting, and refuses to change device ACLs or install Unrestricted. Existing driver is shared and is not automatically uninstalled with SYNCORE. No runtime UAC or driver installation. Unsupported hardware/anti-cheat policy produces no CPU reading; security controls are never disabled.

Sources: https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/tag/v0.9.6 and https://github.com/namazso/PawnIO.Setup/releases/tag/2.2.0

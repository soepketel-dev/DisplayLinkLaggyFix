# DisplayLink Laggy Fix (P-core fork)

Fork of [liyafe1997/DisplayLinkLaggyFix](https://github.com/liyafe1997/DisplayLinkLaggyFix). On top of setting the DisplayLink process to high priority, this version keeps it off the E-cores on Intel hybrid CPUs (12th gen and newer, with P-cores and E-cores).

# Background
DisplayLink Windows driver uses a User-Mode process to render graphics to the device. As default, the process CPU priority is NORMAL. So, when the CPU load is high, the DisplayLink graphics will become laggy.

In Windows 10 and above, the DisplayLink driver use [WUDFHost.exe] to load its driver. The dll be loaded is [dlidusb3.dll] or [dlidusb2.dll] (From the name, seems it will load different dll when the DisplayLink device is connected to different USB Bus, USB2.0/USB3.0).

In Windows 7/8/8.1, the process is [DisplayLinkManager.exe], no [dlidusbx.dll].

## Hybrid CPUs (P-cores / E-cores)
`WUDFHost.exe` runs in the background without a window, so Windows 11 treats it as low-importance work (EcoQoS) and prefers to run it on the E-cores. With a DisplayLink dock driving one or more high-resolution screens, the E-cores can end up at 100% while the P-cores are idle, and the DisplayLink screens become laggy. The CPU load does not show up under "Apps" in Task Manager; it is visible on the Details tab as `WUDFHost.exe`.

# What it does
The program finds the DisplayLink process and, for that process:

1. Sets the priority to **High**.
2. Turns off power throttling (**EcoQoS**), so Windows no longer treats it as background work.
3. On a hybrid CPU, sets the **affinity to the P-cores only**. The P-cores are detected automatically through Windows' CPU set information (the logical processors with the highest efficiency class), so no CPU numbers need to be configured. On a CPU without E-cores the affinity is left unchanged.

It uses WMI to listen for a specific process to start (in Windows 10/11, `WUDFHost.exe`). Because the DisplayLink dll may not be loaded yet when a new `WUDFHost.exe` starts, the settings are applied to every new `WUDFHost.exe` and the program then reports whether it is the DisplayLink one. Other drivers that use `WUDFHost.exe` barely use CPU, so pinning them to the P-cores as well makes no practical difference.

Example output on a CPU with 12 P-core threads and 4 E-cores:
```
Hybrid CPU detected. P-cores affinity mask: 0xFFF
...
[WUDFHost.exe] Found. PID=2168
  Priority set to high.
  Power throttling (EcoQoS) disabled.
  Affinity set to P-cores (mask 0xFFF).
2168 is a DisplayLink process.
```

Note: this moves the DisplayLink work to the P-cores, it does not reduce it. Expect somewhat more heat and fan noise, and a bit less CPU headroom for games.

# Usage
Be careful, please use the 64-bit (x64) version in 64-bit Windows. (32-bit version does not work in 64-bit OS because 32-bit process can not access 64-bit process in 64-bit Windows)

**For Windows on `ARM64` system, you should use the `x64` version!**

The first argument is the process name to be looked for (without .exe). The second argument is the dll name prefix to be looked for.

In Windows 10+, you can just run it without any arguments. it will set [WUDFHost] as the process name and [dlidusb] as the dll name prefix.

In Windows 7/8/8.1, you can run:
```
DisplaylinkLaggyFix_x64.exe DisplayLinkManager DisplayLinkManager
```
You have to run this program with Administrator privileges (right-click, **Run as administrator**); without them it reports "Access denied". The exe is not code-signed, so Windows SmartScreen may warn the first time: click **More info**, then **Run anyway**. You can run it from the desktop to test it at the first time.

Once you found it is working well, it is suggested to run this program by Windows's Task Scheduler:
- **General:** run as user [SYSTEM], and tick **Run with highest privileges**.
- **Triggers:** At startup.
- **Conditions:** untick **Start the task only if the computer is on AC power**, otherwise it will not start on battery.
- **Settings:** disable the two options about [Stop the task......].

![image](https://user-images.githubusercontent.com/18359157/209885320-deb4bdae-8978-410a-a11a-e7d53d5f45ef.png)

![image](https://user-images.githubusercontent.com/18359157/209885380-631375a9-b6ca-4fc1-9e8c-e2093ad36abf.png)

![image](https://user-images.githubusercontent.com/18359157/209885419-63b953a7-6791-48d6-9a49-91feca3a1082.png)

# Building
Open `DisplaylinkLaggyFix.sln` in Visual Studio, or build with the C# compiler that ships with Windows (.NET Framework 4):
```
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe -platform:x64 -optimize+ -r:System.Management.dll -out:DisplaylinkLaggyFix_x64.exe DisplaylinkLaggyFix\Program.cs DisplaylinkLaggyFix\Properties\AssemblyInfo.cs
```
Use `-platform:x86` and `-out:DisplaylinkLaggyFix_x86.exe` for the 32-bit version.

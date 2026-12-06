using System;
using System.Management;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DisplaylinkLaggyFix
{
    class Program
    {
        static ProcessPriorityClass highPriority = ProcessPriorityClass.High;
        static string DisplayLinkProcessName = "WUDFHost";
        static string DisplayLinkDLLname = "dlidusb";

        // Affinity mask of the performance cores (P-cores) on hybrid CPUs. 0 = not a hybrid CPU, leave affinity alone.
        static long PCoreMask = 0;

        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_POWER_THROTTLING_STATE
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        const int ProcessPowerThrottling = 4;
        const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
        const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetProcessInformation(IntPtr hProcess, int processInformationClass, ref PROCESS_POWER_THROTTLING_STATE processInformation, uint processInformationSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetSystemCpuSetInformation(IntPtr information, uint bufferLength, out uint returnedLength, IntPtr process, uint flags);

        // Uses the CPU set information (Windows 10+) to find the logical processors with the highest
        // EfficiencyClass, i.e. the P-cores. Returns 0 if all cores are the same (no hybrid CPU) or on error.
        static long DetectPCoreMask()
        {
            try
            {
                uint len;
                GetSystemCpuSetInformation(IntPtr.Zero, 0, out len, IntPtr.Zero, 0);
                if (len == 0) return 0;
                IntPtr buf = Marshal.AllocHGlobal((int)len);
                try
                {
                    if (!GetSystemCpuSetInformation(buf, len, out len, IntPtr.Zero, 0)) return 0;

                    int[] lpIndex = new int[256];
                    int[] effClass = new int[256];
                    int count = 0;
                    int maxClass = 0, minClass = 255;
                    int offset = 0;
                    while (offset < len && count < 256)
                    {
                        int size = Marshal.ReadInt32(buf, offset);
                        if (size <= 0) break;
                        int type = Marshal.ReadInt32(buf, offset + 4);
                        if (type == 0) // CpuSetInformation
                        {
                            short group = Marshal.ReadInt16(buf, offset + 12);
                            int lp = Marshal.ReadByte(buf, offset + 14);
                            int eff = Marshal.ReadByte(buf, offset + 18);
                            if (group == 0 && lp < 64)
                            {
                                lpIndex[count] = lp;
                                effClass[count] = eff;
                                count++;
                                if (eff > maxClass) maxClass = eff;
                                if (eff < minClass) minClass = eff;
                            }
                        }
                        offset += size;
                    }

                    if (count == 0 || maxClass == minClass) return 0;

                    long mask = 0;
                    for (int i = 0; i < count; i++)
                    {
                        if (effClass[i] == maxClass) mask |= 1L << lpIndex[i];
                    }
                    return mask;
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Could not detect P-cores: " + ex.Message);
                return 0;
            }
        }

        static void ApplyTweaks(Process proc)
        {
            try
            {
                proc.PriorityClass = highPriority;
                Console.WriteLine("  Priority set to high.");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  Could not set priority: " + ex.Message);
            }

            // Opt the process out of EcoQoS / power throttling, which makes Windows prefer the E-cores.
            try
            {
                PROCESS_POWER_THROTTLING_STATE state = new PROCESS_POWER_THROTTLING_STATE();
                state.Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION;
                state.ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED;
                state.StateMask = 0; // 0 = throttling off
                if (SetProcessInformation(proc.Handle, ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf(state)))
                    Console.WriteLine("  Power throttling (EcoQoS) disabled.");
                else
                    Console.WriteLine("  Could not disable power throttling, error " + Marshal.GetLastWin32Error());
            }
            catch (Exception ex)
            {
                Console.WriteLine("  Could not disable power throttling: " + ex.Message);
            }

            if (PCoreMask != 0)
            {
                try
                {
                    proc.ProcessorAffinity = new IntPtr(PCoreMask);
                    Console.WriteLine("  Affinity set to P-cores (mask 0x" + PCoreMask.ToString("X") + ").");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("  Could not set affinity: " + ex.Message);
                }
            }
        }

        static void FindAndSetPriority()
        {
            Process[] procs = Process.GetProcessesByName(DisplayLinkProcessName);
            foreach (var proc in procs)
            {
                try
                {
                    foreach (var module in proc.Modules)
                    {
                        if (module.ToString().Contains(DisplayLinkDLLname))
                        {
                            Console.WriteLine("DisplayLink process has been found (PID=" + proc.Id + ").");
                            ApplyTweaks(proc);
                            return;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Could not inspect PID " + proc.Id + ": " + ex.Message + " (run as Administrator/SYSTEM)");
                }
            }
        }
        static void HandleEvent(object sender, EventArrivedEventArgs e)
        {
            uint pid = (uint)e.NewEvent.Properties["ProcessID"].Value;
            Console.WriteLine("["+ DisplayLinkProcessName + ".exe] Found. PID=" + pid.ToString());
            Process dlProcess = Process.GetProcessById((int)pid);
            // Apply right away: the DisplayLink dll may not be loaded yet when the process has just started.
            ApplyTweaks(dlProcess);

            foreach (var module in dlProcess.Modules)
            {
                if (module.ToString().Contains(DisplayLinkDLLname))
                {
                    Console.WriteLine(pid.ToString() + " is a DisplayLink process.\r\n");
                    return;
                }
            }
            Console.WriteLine("It's not a DisplayLink process. Ignored.");
            return;
        }

        static void Main(string[] args)
        {
            if (Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess)
            {
                Console.WriteLine("Please run the 64bit version of this program on 64bit OS.");
                Environment.Exit(1);
            }

            Console.WriteLine("If you can see this window, please use [Task Scheduler] to run this program(when computer starts), and set the runner user as [SYSTEM].\r\n\r\n");
            if (args.Length == 0)
            {
                Console.WriteLine("No arguments, use [WUDFHost] as DisplayLink process name.");
                Console.WriteLine("Use [dlidusb] as dll name.");
            }
            else if (args.Length == 1)
            {
                if (args[0].Contains(".exe"))
                {
                    Console.WriteLine("Please don't put [.exe] in the argument. Just put the name, like [WUDFHost].");
                    Environment.Exit(1);
                }
                Console.WriteLine("Use [" + args[0] + "] as DisplayLink process name.");
                Console.WriteLine("Use [dlidusb] as dll name.");
                DisplayLinkProcessName = args[0];
            }
            else if (args.Length == 2)
            {
                if (args[0].Contains(".exe"))
                {
                    Console.WriteLine("Please don't put [.exe] in the argument. Just put the name, like [WUDFHost].");
                    Environment.Exit(1);
                }
                Console.WriteLine("Use [" + args[0] + "] as DisplayLink process name.");
                Console.WriteLine("Use [" + args[1] + "] as dll name.");
                DisplayLinkProcessName = args[0];
                DisplayLinkDLLname = args[1];
            }
            else
            {
                Console.WriteLine("Too many arguments.");
                Environment.Exit(1);
            }

            PCoreMask = DetectPCoreMask();
            if (PCoreMask != 0)
                Console.WriteLine("Hybrid CPU detected. P-cores affinity mask: 0x" + PCoreMask.ToString("X"));
            else
                Console.WriteLine("No hybrid CPU (P/E-cores) detected. Affinity will not be changed.");

            FindAndSetPriority();
            Console.WriteLine(" ");
            Console.WriteLine("Initializing WMI...");


            ManagementEventWatcher watcher = new ManagementEventWatcher();
            WqlEventQuery query = new WqlEventQuery("SELECT * FROM Win32_ProcessStartTrace WHERE ProcessName='"+ DisplayLinkProcessName + ".exe'");
            watcher.EventArrived += new EventArrivedEventHandler(HandleEvent);
            watcher.Query = query;
            watcher.Start();

            while (true)
            {
                Console.WriteLine("Listening for new ["+ DisplayLinkProcessName + ".exe]");
                watcher.WaitForNextEvent();

            }
        }
    }
}

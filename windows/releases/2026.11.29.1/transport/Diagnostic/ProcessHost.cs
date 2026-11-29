// Local diagnostic process owner. No lookup/termination by process name or PID.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace KzVkDiagnostic {
    public sealed class ProbeResult { public int ExitCode; public string Output; }
    public sealed class ProcessHost : IDisposable {
        [StructLayout(LayoutKind.Sequential)] struct BasicLimits { public long ProcessUserTime, JobUserTime; public uint Flags; public UIntPtr MinWS, MaxWS; public uint ActiveProcesses; public UIntPtr Affinity; public uint Priority, Scheduling; }
        [StructLayout(LayoutKind.Sequential)] struct Counters { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }
        [StructLayout(LayoutKind.Sequential)] struct ExtendedLimits { public BasicLimits Basic; public Counters IO; public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory; }
        [StructLayout(LayoutKind.Sequential)] struct BasicAccounting { public long TotalUserTime, TotalKernelTime, PeriodUserTime, PeriodKernelTime; public uint TotalPageFaults, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses; }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateJobObject(IntPtr attrs,string name);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetInformationJobObject(IntPtr job,int info,ref ExtendedLimits limits,uint size);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool TerminateJobObject(IntPtr job,uint exitCode);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool QueryInformationJobObject(IntPtr job,int info,out BasicAccounting accounting,uint size,out uint returned);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        IntPtr job;
        readonly List<Process> children = new List<Process>();
        string latestLine;
        public string LatestStatus { get { return Interlocked.CompareExchange(ref latestLine,null,null); } }

        public ProcessHost() {
            job=CreateJobObject(IntPtr.Zero,null);
            if(job==IntPtr.Zero) throw new InvalidOperationException("Cannot create private child-process job.");
            var limits=new ExtendedLimits(); limits.Basic.Flags=0x2000; // KILL_ON_JOB_CLOSE
            if(!SetInformationJobObject(job,9,ref limits,(uint)Marshal.SizeOf(typeof(ExtendedLimits)))) { CloseHandle(job); job=IntPtr.Zero; throw new InvalidOperationException("Cannot constrain private child-process job."); }
        }
        public Process Start(string executable,string arguments,bool captureStatus) {
            return StartOwned(executable,arguments,line=>{if(captureStatus)Interlocked.Exchange(ref latestLine,line);});
        }
        public Process StartReporting(string executable,string arguments,Action<string> onOutput,string modulePath) {
            return StartOwned(executable,arguments,onOutput,modulePath);
        }
        Process StartOwned(string executable,string arguments,Action<string> onOutput,string modulePath = null) {
            var p=new Process();
            p.StartInfo=new ProcessStartInfo(executable,arguments) { UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=System.IO.Path.GetDirectoryName(executable) };
            // A GUI launched from PowerShell 7 otherwise inherits its incompatible module path.
            // Use only the OS-owned Windows PowerShell modules for the diagnostic controller.
            if(modulePath!=null) p.StartInfo.EnvironmentVariables["PSModulePath"]=modulePath;
            p.OutputDataReceived+=(s,e)=>{ if(e.Data!=null && e.Data.Length<=8192) onOutput(e.Data); };
            p.ErrorDataReceived+=(s,e)=>{}; // Raw upstream output must never reach a log/chat.
            if(!p.Start()) { p.Dispose(); throw new InvalidOperationException("Child process failed to start."); }
            children.Add(p);
            if(!AssignProcessToJobObject(job,p.Handle)) { try {p.Kill();p.WaitForExit(3000);}catch{} throw new InvalidOperationException("Child cannot join private lifetime job; only that new child was stopped."); }
            p.BeginOutputReadLine(); p.BeginErrorReadLine(); return p;
        }
        public ProbeResult Probe(string executable,string arguments,int timeoutMs) {
            var buffer=new StringBuilder();var guard=new object();
            var p=StartOwned(executable,arguments,line=>{lock(guard){if(buffer.Length+line.Length+1<=4096)buffer.AppendLine(line);}});
            if(!p.WaitForExit(timeoutMs))return new ProbeResult {ExitCode=-1,Output=""};
            p.WaitForExit(); // Flush the finite redirected output after process exit.
            lock(guard){return new ProbeResult {ExitCode=p.ExitCode,Output=buffer.ToString()};}
        }
        public static int Check(string executable,string arguments,int timeoutMs) {
            using(var host=new ProcessHost()) {
                var p=host.Start(executable,arguments,false);
                if(!p.WaitForExit(timeoutMs)) return -1;
                return p.ExitCode;
            }
        }
        public void Dispose() {
            bool failed=false;
            if(job!=IntPtr.Zero) {
                // Keep the job handle until all members, including grandchildren of
                // a PowerShell controller, have terminated. A parent exit alone is
                // not confirmation that its diagnostic process tree is gone.
                try {
                    if(!TerminateJobObject(job,0))failed=true;
                    bool empty=false;
                    var deadline=DateTime.UtcNow.AddSeconds(5);
                    do {
                        BasicAccounting accounting;uint returned;
                        if(!QueryInformationJobObject(job,1,out accounting,(uint)Marshal.SizeOf(typeof(BasicAccounting)),out returned)) { failed=true;break; }
                        if(accounting.ActiveProcesses==0) { empty=true;break; }
                        Thread.Sleep(25);
                    } while(DateTime.UtcNow<deadline);
                    if(!empty)failed=true;
                } finally {
                    // KILL_ON_JOB_CLOSE remains a last-resort lifetime safeguard.
                    if(!CloseHandle(job))failed=true;job=IntPtr.Zero;
                }
            }
            foreach(var p in children) {
                try { if(!p.WaitForExit(3000)) { p.Kill();if(!p.WaitForExit(3000))failed=true; } }
                catch { failed=true; }
                p.Dispose();
            }
            children.Clear();
            if(failed)throw new InvalidOperationException("Could not confirm shutdown of an owned diagnostic child. Existing VPN processes were not targeted.");
        }
    }
}

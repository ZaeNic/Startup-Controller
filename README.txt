STARTUP CONTROLLER
==================

A simple, safety-first startup manager for Windows 10/11. It lists startup
apps from the registry and the Startup folders, plus Windows services, and
lets you enable, disable or remove them. Critical Windows services are locked.


STARTUP APPS TAB
----------------
Shows entries from:
  - HKCU\Software\Microsoft\Windows\CurrentVersion\Run
  - HKLM\Software\Microsoft\Windows\CurrentVersion\Run
  - HKLM\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run
  - The user and common Startup folders

Actions:
  Enable            Turn a disabled entry back on.
  Disable           Stop it from running at sign-in (reversible).
  Remove            Delete the startup entry. The app itself is not removed.
  Disable third-party
                    Disable every enabled non-Microsoft startup entry at once.
                    Security software is skipped automatically.

Select multiple rows with Ctrl+click to enable, disable or remove several at
once. Bulk enable/disable asks for confirmation first.

Startup folder shortcuts are disabled by renaming them with a .disabled
suffix, and enabled by restoring the original name. Registry entries use the
same StartupApproved mechanism as Task Manager.


SERVICES TAB
------------
Shows installed Win32 services with their status, startup type and publisher.

Actions:
  Start / Stop      Start or stop the selected service.
  Startup type      Automatic, Manual or Disabled, then Apply.
  Disable junk services
                    Disables a short, safe list of optional services:
                    telemetry, error reporting, Xbox, fax, maps, retail demo,
                    phone, insider and remote registry.

Service actions and "Disable junk services" require administrator mode. In
limited mode they are disabled and the status line explains why.

Protected services (RPC, DCOM, audio, networking, security, update, profile,
shell and other core Windows services) are shown in orange and cannot be
changed. The app refuses to touch them even if asked.


SEARCH
------
The search box filters both tabs as you type. It matches names, display
names, publishers, commands, locations, status and startup type.

When a filter is active, the count line shows how many items are visible out
of the total, for example "Showing 1 of 278 services - 1 running".


ADMINISTRATOR MODE
------------------
Startup entries under HKCU and the user Startup folder work without elevation.
Changing HKLM entries, common Startup folder items, and services needs admin
rights. The app starts in limited mode and shows a "Restart as administrator"
button when needed. Nothing is changed silently.


SAFETY
------
- Removing a startup entry always asks for confirmation.
- Bulk enable/disable, bulk third-party disable and "Disable junk services"
  ask before changing anything.
- Removing a startup entry never uninstalls the program.
- Protected Windows services are hard-blocked.
- Security software is excluded from the third-party bulk disable.
- All changes are reversible from the same screen, except Remove, which only
  deletes the startup entry; the app itself remains installed.
- If Windows ever behaves badly after disabling a service, set its startup
  type back to Manual or Automatic here, or use System Restore.


RUN
---
Double-click StartupController.exe. No installation needed.
Works on Windows 10/11 using the built-in .NET Framework.


SOURCE / REBUILD
----------------
StartupController.cs is the full source. Rebuild with:

    powershell -ExecutionPolicy Bypass -File build.ps1

The script uses the C# compiler included with the .NET Framework, so no
SDK or Visual Studio is required.

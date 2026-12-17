# MyFi Desktop

Windows companion desktop application for **[MyFi](https://github.com/Code-N-Code/MyFi)** — discover nearby Android devices over Bluetooth LE and transfer files, folders, and text/links directly over your local Wi-Fi or hotspot.

---

## Features

- **Automatic BLE Discovery & Pairing Approval**
  - Scans for nearby Android phones running MyFi and opens an in-window pairing card with a 3D device preview (with graceful fallback if WebView2 isn't available).
  - Sends your desktop name over GATT and waits for one-tap approval on the phone before connecting.
- **Manual Wi-Fi / Hotspot Connect**
  - Connect directly using the phone's local server URL (for example `http://192.168.1.42:8080`) when Bluetooth is unavailable.
- **Two-Way Share & Chat Workspace**
  - **Send to Phone:** Pick files, pick folders, or drag & drop files/folders straight into the window (`POST /upload`) with live speed and percentage progress.
  - **Receive from Phone:** Auto-downloads offered files into your configured folder (`Downloads\MyFi` by default) using atomic `.part` transfers, with inline **Open** and **Show in Folder** actions.
  - **Live Text & Link Snippets:** Send and receive messages in real time over local HTTP long-polling (`/api/chat/events` and `/api/chat/message`).
  - **Two-Way Transfer Cancellation:** Cancel active uploads or downloads from either device (`/api/chat/cancel`) and immediately clean up partial files.
  - **Phone Shared Folder Browser:** Browse and download files from a folder shared on your phone (`/api/files`).
- **Persistent Per-Device History & Search**
  - Saves paired phones and chat/transfer history locally in `%LocalAppData%\MyFi Desktop\myfi_desktop_data.json`.
  - Filter chat timelines by `All | Files | Text` or search messages and filenames—even when the phone is offline.
- **Configurable Settings**
  - Customize Desktop display name, default save folder, and auto-download behavior.

---

## Requirements

- **OS:** Windows 10 (build 19041+) or Windows 11
- **Bluetooth LE:** Recommended for automatic nearby discovery (optional if connecting by URL)
- **Companion App:** [MyFi for Android](https://github.com/Code-N-Code/MyFi) on the same Wi-Fi network or hotspot
- **For Building from Source:** [.NET 10 SDK](https://dotnet.microsoft.com/) (with Windows Desktop / WPF workload) and Visual Studio 2022+ (optional)

---

## Build & Run from Source

```powershell
git clone https://github.com/Code-N-Code/MyFi-Desktop.git
cd MyFi-Desktop

dotnet restore "MyFi Desktop.slnx"
dotnet build "MyFi Desktop.slnx"
dotnet run --project "MyFi Desktop\MyFi Desktop.csproj"
```

### Publish a Self-Contained Windows Build

To produce a standalone folder that users can run without installing the .NET runtime:

```powershell
dotnet publish "MyFi Desktop\MyFi Desktop.csproj" -c Release -r win-x64 --self-contained true
```

The output in `MyFi Desktop\bin\Release\net10.0-windows10.0.19041.0\win-x64\publish\` can be zipped or packaged into an installer (e.g., Inno Setup) for GitHub Releases.

---

## Project Structure

```text
MyFi Desktop/
├── BluetoothConnectivity/
│   └── BluetoothConnectionService.cs   # BLE advertisement scanner & GATT pairing client
├── Models/
│   ├── ChatEventItem.cs                # Live chat/transfer event DTOs
│   ├── DesktopDataModels.cs            # Settings, paired devices, and chat timeline models
│   └── SharedFileItem.cs               # Phone shared-folder item DTO
├── Services/
│   ├── DesktopStorageService.cs        # JSON persistence in %LocalAppData%\MyFi Desktop
│   └── ShareClientService.cs           # HTTP client (chat long-poll, upload, .part download, cancel)
├── Assets/                             # App icons & 3D WebView2 pairing model viewer
├── MainWindow.xaml                     # Home, Chat, Settings, and overlay UI
└── MainWindow.xaml.cs                  # UI state, transfer queue, and live event handling
```

---

## How It Connects to Android

| Step | Mechanism |
| --- | --- |
| 1. Discovery | Windows scans BLE advertisements for the MyFi service UUID (`b4250400-fb4b-4746-b2b0-93f0e61122c6`). |
| 2. Pairing | Desktop writes its name to `CONNECTION_REQUEST_CHAR_UUID` and reads approval + server URL from `CONNECTION_INFO_CHAR_UUID`. |
| 3. Transfers & Chat | Desktop communicates with the phone's local `ShareServer` over Wi-Fi (`/api/chat/events`, `/api/chat/message`, `/api/chat/cancel`, `/get-file`, `/upload`, `/api/files`). |

---

## License

Copyright 2026 Waqar Ahmad (Code-N-Code)

This program is free software under the **GNU General Public License v3.0 (GPL-3.0)**. See [LICENSE](LICENSE) for details.


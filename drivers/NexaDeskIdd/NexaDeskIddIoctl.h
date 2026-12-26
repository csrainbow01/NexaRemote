#pragma once

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

// Device interface GUID for NexaDesk Virtual Display Adapter (UMDF2 + IddCx).
// {d78d11da-2901-4014-acc2-71e67824235b}
#ifdef DEFINE_GUID
DEFINE_GUID(
    GUID_DEVINTERFACE_NEXADESK_IDD,
    0xd78d11da, 0x2901, 0x4014,
    0xac, 0xc2, 0x71, 0xe6, 0x78, 0x24, 0x23, 0x5b);
#endif

#define NEXADESK_IDD_PROTOCOL_VERSION 1u

#define NEXADESK_IDD_HWID_ROOT L"Root\\NexaDeskIdd"
#define NEXADESK_IDD_HWID_SW   L"NexaDeskIdd"

// FILE_DEVICE_VIDEO (0x00000023), METHOD_BUFFERED (0), FILE_ANY_ACCESS (0)
#define IOCTL_NEXADESK_IDD_PING     CTL_CODE(0x00000023, 0x800, 0, 0)
#define IOCTL_NEXADESK_IDD_SET_MODE CTL_CODE(0x00000023, 0x801, 0, 0)
#define IOCTL_NEXADESK_IDD_UNPLUG   CTL_CODE(0x00000023, 0x802, 0, 0)

// Flags for NEXADESK_IDD_MODE_REQ::flags
// Force a monitor departure + arrival cycle instead of an in-place mode update.
#define NEXADESK_IDD_FLAG_FORCE_REPLUG 0x00000001u
// Keep the virtual monitor plugged in after the caller closes its file handle.
// When omitted, closing the owning handle automatically unplugs the display.
#define NEXADESK_IDD_FLAG_PERSIST      0x00000002u

typedef struct _NEXADESK_IDD_MODE_REQ {
    uint32_t width;       // Backing pixel width (320..=3840)
    uint32_t height;      // Backing pixel height (320..=3840)
    uint32_t refresh_hz;  // Target refresh rate (30..=120, default 60)
    uint32_t flags;       // NEXADESK_IDD_FLAG_*
} NEXADESK_IDD_MODE_REQ;

typedef struct _NEXADESK_IDD_STATUS {
    uint32_t version;           // NEXADESK_IDD_PROTOCOL_VERSION
    uint32_t plugged;           // 0 = unplugged, 1 = monitor present
    uint32_t width;             // Active mode width (0 when unplugged)
    uint32_t height;            // Active mode height (0 when unplugged)
    uint32_t refresh_hz;        // Active refresh rate (0 when unplugged)
    uint32_t connector_index;   // Always 0 for single-monitor adapter
    uint32_t adapter_luid_low;  // Render adapter LUID.LowPart (0 until swapchain assigned)
    int32_t  adapter_luid_high; // Render adapter LUID.HighPart
} NEXADESK_IDD_STATUS;

#ifdef __cplusplus
}
#endif

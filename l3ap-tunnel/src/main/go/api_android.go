package main

/*
#include "bridge.h"
*/
import "C"

import (
	"encoding/json"
	"os"
	"sync"
	"sync/atomic"

	"l3ap/pkg/l3aplib"
)

func init() {
	if os.Getenv("SSL_CERT_DIR") == "" {
		if st, err := os.Stat("/apex/com.android.conscrypt/cacerts"); err == nil && st.IsDir() {
			_ = os.Setenv("SSL_CERT_DIR", "/apex/com.android.conscrypt/cacerts")
		}
	}
}

var (
	mu        sync.Mutex
	nextID    atomic.Int64
	instances = map[int64]*l3aplib.Instance{}
	lastErr   string
)

//export l3apStart
func l3apStart(profileJSON, username, password *C.char, protectorHandle C.int64_t) C.int64_t {
	if profileJSON == nil || username == nil || password == nil || protectorHandle == 0 {
		mu.Lock()
		lastErr = "invalid null argument to l3apStart"
		mu.Unlock()
		return 0
	}
	u := C.GoString(username)
	p := C.GoString(password)
	if u == "" || p == "" {
		mu.Lock()
		lastErr = "non-empty SOCKS5 credentials are required"
		mu.Unlock()
		return 0
	}
	var raw map[string]any
	if err := json.Unmarshal([]byte(C.GoString(profileJSON)), &raw); err != nil || raw == nil {
		mu.Lock()
		if err != nil {
			lastErr = err.Error()
		} else {
			lastErr = "profile JSON must be an object"
		}
		mu.Unlock()
		return 0
	}
	raw["username"] = u
	raw["password"] = p
	raw["socks_addr"] = "127.0.0.1:0"
	laneMode, _ := raw["lane_mode"].(string)
	if laneMode == "" || laneMode == "auto" {
		// Start immediately on h2-frag and progressively self-tune across h2-frag,
		// h2-plain, h3-udp, h3-hop, and split in the background with zero-drop switches.
		raw["lane_mode"] = "adaptive"
		raw["auto_probe"] = false
	}
	merged, err := json.Marshal(raw)
	if err != nil {
		mu.Lock()
		lastErr = err.Error()
		mu.Unlock()
		return 0
	}
	var protectFn func(fd int) bool
	if protectorHandle != 0 {
		h := protectorHandle
		protectFn = func(fd int) bool {
			return C.l3ap_protect_fd(h, C.int(fd)) != 0
		}
	}
	inst, err := l3aplib.StartWithProtector(string(merged), protectFn)
	if err != nil {
		mu.Lock()
		lastErr = err.Error()
		mu.Unlock()
		return 0
	}
	id := nextID.Add(1)
	mu.Lock()
	instances[id] = inst
	lastErr = ""
	mu.Unlock()
	return C.int64_t(id)
}

//export l3apLastError
func l3apLastError() *C.char {
	mu.Lock()
	msg := lastErr
	mu.Unlock()
	return C.CString(msg)
}

func getInst(id C.int64_t) *l3aplib.Instance {
	mu.Lock()
	defer mu.Unlock()
	return instances[int64(id)]
}

//export l3apPort
func l3apPort(id C.int64_t) C.int {
	if inst := getInst(id); inst != nil {
		return C.int(inst.Port())
	}
	return 0
}

//export l3apConnected
func l3apConnected(id C.int64_t) C.int {
	if inst := getInst(id); inst != nil && inst.IsConnected() {
		return 1
	}
	return 0
}

//export l3apBytesSent
func l3apBytesSent(id C.int64_t) C.int64_t {
	if inst := getInst(id); inst != nil {
		return C.int64_t(inst.BytesSent())
	}
	return 0
}

//export l3apBytesReceived
func l3apBytesReceived(id C.int64_t) C.int64_t {
	if inst := getInst(id); inst != nil {
		return C.int64_t(inst.BytesReceived())
	}
	return 0
}

//export l3apStatsJSON
func l3apStatsJSON(id C.int64_t) *C.char {
	if inst := getInst(id); inst != nil {
		return C.CString(inst.StatsJSON())
	}
	return C.CString("{}")
}

//export l3apTriggerReprobe
func l3apTriggerReprobe(id C.int64_t) {
	if inst := getInst(id); inst != nil {
		inst.TriggerReprobe()
	}
}

//export l3apStop
func l3apStop(id C.int64_t) {
	mu.Lock()
	inst := instances[int64(id)]
	delete(instances, int64(id))
	mu.Unlock()
	if inst != nil {
		_ = inst.Close()
	}
}

func main() {}

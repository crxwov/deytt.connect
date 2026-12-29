package transport

import (
	"bytes"
	"math/rand"
	"testing"
)

func TestCompressionWireMarkers(t *testing.T) {
	raw := make([]byte, 4096)
	rand.New(rand.NewSource(1)).Read(raw)
	for _, tc := range []struct {
		data   []byte
		marker byte
	}{
		{nil, 0},
		{raw[:MinCompressSize], 0},
		{raw, 0},
		{make([]byte, 4096), CompressionMarker},
	} {
		frame := compress(tc.data)
		got, err := decompress(frame)
		if frame[0] != tc.marker || err != nil || !bytes.Equal(got, tc.data) {
			t.Fatalf("length %d: marker %x, error %v", len(tc.data), frame[0], err)
		}
	}
}

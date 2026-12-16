package main

import (
	"os"
	"strconv"
	"unsafe"

	"golang.org/x/sys/windows"
)

func main() {
	if len(os.Args) != 3 && len(os.Args) != 4 {
		os.Exit(1)
	}
	mapping, e1 := strconv.ParseUint(os.Args[1], 10, 64)
	signal, e2 := strconv.ParseUint(os.Args[2], 10, 64)
	if e1 != nil || e2 != nil || mapping == 0 || signal == 0 {
		os.Exit(1)
	}
	memory, err := windows.MapViewOfFile(windows.Handle(mapping), windows.FILE_MAP_WRITE, 0, 0, unsafe.Sizeof(exchange{}))
	if err != nil {
		os.Exit(1)
	}
	var feedback uint64
	if len(os.Args) == 4 {
		feedback, err = strconv.ParseUint(os.Args[3], 10, 64)
		if err != nil || feedback == 0 {
			os.Exit(1)
		}
	}
	os.Exit(run((*exchange)(unsafe.Pointer(memory)), windows.Handle(signal), windows.Handle(feedback)))
}

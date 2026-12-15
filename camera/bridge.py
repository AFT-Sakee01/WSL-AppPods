#!/usr/bin/python3
# Linux ARM64 V4L2 ABI verified against linux/videodev2.h. Only V4L2 STREAMON
# (not discovery/open) starts the Windows reader. No port, file or frame logging.
import fcntl, os, select, struct, subprocess, sys, time

idx = int(sys.argv[1])
if idx not in (0,1): raise ValueError("Unexpected camera")
node = f"/dev/video{idx}"
exe = os.environ["WSL_APPPODS_CAMERA_EXE"]
fd = os.open(node, os.O_RDWR | os.O_NONBLOCK)
fmt = bytearray(208)
struct.pack_into("I",fmt,0,2)
struct.pack_into("II4sIIII",fmt,8,640,480,b"YUYV",1,1280,614400,1)
fcntl.ioctl(fd,0xc0d05605,fmt)
if struct.unpack_from("II4s",fmt,8) != (640,480,b"YUYV"):
    raise RuntimeError("Unexpected V4L2 format")
# v4l2loopback 0.15.3 V4L2_EVENT_PRI_CLIENT_USAGE, SEND_INITIAL.
fcntl.ioctl(fd,0x4020565a,struct.pack("III20x",0x08e00000+0x08000000+1,0,1))
black = bytes((16,128,16,128))*153600
os.write(fd,black)
poll=select.poll()
poll.register(fd,select.POLLPRI)
proc=None
data=bytearray()
def stop():
    global proc
    if proc is None: return
    poll.unregister(proc.stdout)
    # Close both pipes so the child exits even when waiting for a camera or a blocked write.
    proc.stdin.close()
    proc.stdout.close()
    try: proc.wait(timeout=1.5)
    except subprocess.TimeoutExpired:
        proc.kill()
        proc.wait(timeout=2)
    proc=None
    data.clear()
    for _ in range(4): os.write(fd,black)

try:
    while True:
        events=poll.poll(400 if proc else -1)
        for fileno,flags in events:
            if fileno==fd:
                if not flags & select.POLLPRI: raise RuntimeError("camera disconnected")
                ev=bytearray(136)
                fcntl.ioctl(fd,0x80885659,ev)
                active=struct.unpack_from("I",ev,8)[0]
                if not active:
                    stop()
                elif proc is None:
                    proc=subprocess.Popen([exe,"stream"],stdin=subprocess.PIPE,stdout=subprocess.PIPE,
                                          bufsize=0,cwd="/mnt/c/Windows")
                    poll.register(proc.stdout,select.POLLIN)
                    beat=0
                    last=time.monotonic()
            elif proc and fileno==proc.stdout.fileno():
                chunk=os.read(fileno,len(black)-len(data))
                if not chunk:
                    stop()
                    continue
                data.extend(chunk)
                if len(data)==len(black):
                    os.write(fd,data)
                    data.clear()
                    last=time.monotonic()
        if proc:
            now=time.monotonic()
            if now-last>9: stop()
            elif now-beat>=0.4:
                proc.stdin.write(b"\x01")
                beat=now
finally:
    stop()
    os.close(fd)

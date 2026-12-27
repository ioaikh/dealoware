#!/usr/bin/env bash
# Throwaway: once a second, the machine's pressure, disk and busiest processes.
work="$1"
prev_io=""; 
while :; do
  now=$(date +%s)
  io=$(awk '/some/{print $2}' /proc/pressure/io); cpu=$(awk '/some/{print $2}' /proc/pressure/cpu); mem=$(awk '/some/{print $2}' /proc/pressure/memory)
  steal=$(awk '/^cpu /{print $9}' /proc/stat); tot=$(awk '/^cpu /{print $2+$3+$4}' /proc/stat); iow=$(awk '/^cpu /{print $6}' /proc/stat)
  wal=$(stat -c %s "$work/e2e.db-wal" 2>/dev/null || echo none); db=$(stat -c %s "$work/e2e.db" 2>/dev/null)
  flush=$(awk '$3 ~ /^(sd[a-z]|nvme[0-9]n[0-9]|vd[a-z])$/{printf "%s:w%s,wms%s,sect%s,q%s,fl%s,flms%s ",$3,$8,$11,$10,$12,$19,$20}' /proc/diskstats)
  procs=$(top -b -n 2 -d 0.5 -w 200 | awk '/^top/{n++} n==2 && $1 ~ /^[0-9]+$/ && $9 > 15 {printf "%s=%s ", $12, $9}')
  echo "$now io=$io cpu=$cpu mem=$mem busy=$tot steal=$steal iowait=$iow wal=$wal db=$db $flush $procs"
  sleep 0.4
done >> "$work/sampler.log"

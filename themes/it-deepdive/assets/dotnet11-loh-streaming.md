---
id: dotnet11-loh-streaming
title: ".NET 11 대용량 스트림 LOH 방어 패턴"
creator: "Studio Engineering Notes"
license: owned-original
tags: dotnet, loh, streaming
---
85KB 이상의 미디어 데이터를 byte[]로 적재하면 Large Object Heap에 직행하여 Gen 2 Full GC를 유발합니다.
Stream.CopyToAsync로 파일 스트림에 직결하면 메모리 피크를 일정하게 유지할 수 있습니다.

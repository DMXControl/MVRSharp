# Changelog

## 0.1.0 – unreleased

First release: the MVR 1.6 format and MVR-xchange.

- `MVRSharp`: read, write, create and validate `.mvr` files, with access to the embedded GDTF fixture types, DMX modes
  and DMX ranges through GDTFSharp (0.1.1 or later: geometry rotations of the fixture types are read the right way round).
  Unknown content is kept.
- `MVRSharp.Xchange`: share MVR files in a local group (TCP mode, mDNS) or through a server (WebSocket mode, client and server).

# Lotus2MQTT (status + comfort + flash/horn)

Home Assistant add-on that publishes a Lotus Eletre's status from the Lotus cloud to MQTT (`lotus/<VIN>/...`).

This is [nxt67/ha-lotus2mqtt-addon](https://github.com/nxt67/ha-lotus2mqtt-addon) 0.3.0 (commit `f035dce`) with two additions:

- **Flash lights / horn** commands, behind their own option `allow_horn_flash` (off by default).
- `allow_climate` is now **off** by default, so a fresh install is read-only until you decide otherwise.

Everything else is unchanged. The `raw` command stays removed.

> **Status of flash/horn: experimental.** The request is the one the sister cars on the same cloud platform use
> (smart: `pySmartHashtag`, Zeekr). Whether a Lotus acts on it has to be checked at the car: a `success`
> answer from the cloud only means the request was accepted.

## Commands

Comfort, only while `allow_climate` is on:

| Topic | Payload |
|---|---|
| `lotus/<VIN>/cmd/climate` | `ON`, `OFF` or 16–28 (runs 15 minutes) |
| `lotus/<VIN>/cmd/seat_heat_driver`, `.../seat_heat_passenger` | 0–3 |
| `lotus/<VIN>/cmd/steering_wheel_heat` | `ON` / `OFF` |

Flash and horn, only while `allow_horn_flash` is on (at most one every 5 seconds):

| Topic | What it sends |
|---|---|
| `lotus/<VIN>/cmd/flash` | service `RHL`, `rhl` = `light-flash` |
| `lotus/<VIN>/cmd/horn` | service `RHL`, `rhl` = `horn` |
| `lotus/<VIN>/cmd/horn_flash` | service `RHL`, `rhl` = `horn-light-flash` |
| `lotus/<VIN>/cmd/signal_test` | JSON, every field optional: `{"value":"light-flash","duration":0,"serviceId":"RHL","key":"rhl","command":"start"}` |

`signal_test` exists to find the values a Lotus accepts without rebuilding the add-on. It is limited to the
horn/light service (`RHL`, `RHL_2`; key `rhl` or `rhl.*`), so it cannot reach doors, windows or anything else.

The cloud's answer goes to `lotus/<VIN>/cmd_result`. Retained messages are ignored.

## Sign in
1. Put your Lotus account email in `email` (ideally a second account the car is shared with). Save, start.
2. Open https://zivillian.github.io/lotus2mqtt/ , solve the captcha, copy the result into `captcha`. Save, restart.
3. Lotus emails you a code. Put it in `code`. Save, restart.
4. The log says "signed in". Clear `captcha` and `code`.

## Credits and licence

Based on [zivillian/lotus2mqtt](https://github.com/zivillian/lotus2mqtt), with the fixes from
[YvesHese/lotus2mqtt](https://github.com/YvesHese/lotus2mqtt) and the Home Assistant packaging by
[nxt67](https://github.com/nxt67/ha-lotus2mqtt-addon). Licence unchanged, see `LICENSE`.

Changes in 0.4.0 (13 December 2026): flash/horn commands and the `allow_horn_flash` option, in
`lotus2mqtt/src/Commands/RunCommand.cs`, `run.sh` and `config.yaml`. Written with Claude (Anthropic).

Not affiliated with Lotus. Use at your own risk.

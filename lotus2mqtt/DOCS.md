# Lotus2MQTT (status + commands)

Home Assistant add-on that publishes a Lotus Eletre's status from the Lotus cloud to MQTT (`lotus/<VIN>/...`)
and can send the car a set of remote commands.

This is [nxt67/ha-lotus2mqtt-addon](https://github.com/nxt67/ha-lotus2mqtt-addon) 0.3.0 (commit `f035dce`) with additions:

- Every group of commands sits behind its own option, and **all of them are off by default**: a fresh install is read-only.
- Flash lights / horn (0.4.0).
- Charging, battery preheating, locks, windows, sunshade, sentry mode, more comfort commands (0.5.0).
- Tools for finding out what a Lotus accepts without rebuilding the add-on (`probe`, `probe_plan`, `read`).

The `raw` command stays removed.

> **What is proven on a Lotus Eletre:** climate, front seat heating, steering-wheel heating, flash, horn.
> **Everything else is experimental.** The requests are the ones the sister cars on the same cloud platform use
> (smart: `pySmartHashtag`; Geely: `geely-connect`; Zeekr: OpenZeekr). A `success` answer from the cloud only
> means the request was accepted; whether the car acted has to be checked at the car or in the status fields.

## Commands

Payloads: `ON` / `OPEN` / `LOCK` / `START` / `1` switch on, `OFF` / `CLOSE` / `UNLOCK` / `STOP` / `0` switch off.

**Comfort** – option `allow_climate`

| Topic | Payload | Request |
|---|---|---|
| `lotus/<VIN>/cmd/climate` | `ON`, `OFF` or 16–28 (runs 15 minutes) | `RCE_2`, `rce.conditioner`=1, `rce.temp` – proven |
| `.../seat_heat_driver`, `.../seat_heat_passenger` | 0–3 | `RCE_2`, `rce.heat`=front-left / front-right, `rce.level` – proven |
| `.../steering_wheel_heat` | `ON` / `OFF` | `RCE_2`, `rce.heat`=steering_wheel – proven |
| `.../seat_heat_rear_left`, `.../seat_heat_rear_right` | 0–3 | `RCE_2`, `rce.heat`=rear-left / rear-right |
| `.../seat_vent_driver`, `_passenger`, `_rear_left`, `_rear_right` | 0–3 | `RCE_2`, `rce.ventilation`=seat, `rce.level` |
| `.../defrost` | `ON` / `OFF` | `RCE_2`, `rce.conditioner`=2, `rce.level`=2 |
| `.../cabin_vent` | `ON` / `OFF` | `RCC_2`, `rcc.ventilation`=cabin |
| `.../send_destination` | `{"lat":44.17,"lon":28.63,"name":"Home","address":""}` | POST `geelyTCAccess/tcservices/ihu/send/to/car` (smart): a destination for the car's navigation |

**Flash and horn** – option `allow_horn_flash` (at most one every 5 seconds)

| Topic | Request |
|---|---|
| `lotus/<VIN>/cmd/flash` | `RHL`, `rhl`=light-flash – proven |
| `.../horn` | `RHL`, `rhl`=horn – proven |
| `.../horn_flash` | `RHL`, `rhl`=horn-light-flash |
| `.../signal_test` | JSON, every field optional: `{"value":"light-flash","duration":0,"serviceId":"RHL","key":"rhl","command":"start"}` |

**Charging and battery** – option `allow_charging`

| Topic | Payload | Request |
|---|---|---|
| `lotus/<VIN>/cmd/battery_preheat` | `ON` / `OFF` | `ZAN` start / stop (Zeekr); watch `electricVehicleStatus/hvBatteryPreHeatingActive` |
| `.../charging` | `START` / `STOP` | `rcs`, `operation`=1 + `rcs.restart`=1 / `operation`=0 + `rcs.terminate`=1 |
| `.../charge_limit` | 50–100 | `rcs`, `soc`=percent×10, `operation`=4, `rcs.setting`=1 |
| `.../charge_lid` | `OPEN` / `CLOSE` | `RDO` / `RDC`, `target`=front-charge-lid |
| `.../charge_schedule` | `23:00-07:00` or `OFF` | POST `charge-server/ecarx_charge_set`, `bizType` 6 (Geely); `OFF` keeps the times the car has |

**Locks, windows, sentry** – option `allow_access`

| Topic | Payload | Request |
|---|---|---|
| `lotus/<VIN>/cmd/lock` | `LOCK` / `UNLOCK` | `RDL_2` / `RDU_2`, `door`=all |
| `.../trunk` | `OPEN` / `CLOSE` | `RDU_2` / `RDL_2`, `target`=trunk |
| `.../windows` | `OPEN` / `CLOSE` | `RWS_2` start / stop, `target`=window |
| `.../window_vent` | `ON` / `OFF` | `RWS_2` start / stop, `target`=ventilate |
| `.../sunshade` | `OPEN` / `CLOSE` | `RWS_2` start / stop, `target`=sunshade |
| `.../sentry` | `ON` / `OFF` | `RSM` start / stop, `rsm`=6 |

**Finding out what the car accepts** – option `allow_probe` (leave it off in normal use)

| Topic | Payload |
|---|---|
| `lotus/<VIN>/cmd/probe` | `{"serviceId":"ZAN","command":"start","duration":6,"params":{"key":"value"}}` – start/stop only, and only these services: RCE_2, RCC, RCC_2, RHL, RHL_2, RDL, RDL_2, RDU, RDU_2, RDO, RDC, RWS, RWS_2, RCS, rcs, RSM, PCM, ZAN, ZAF, ZAO, RFD, PAI, RCE, RTU, JOU. Remote start is not reachable. |
| `.../read` | `capability`, `travel_plan`, `charge_plan`, `soc` or `state` – read-only queries, answered as they come |
| `.../probe_plan` | a JSON object posted to the charging / trip schedule (`charge-server/ecarx_charge_set`) |

The cloud's answer goes to `lotus/<VIN>/cmd_result`. Retained messages are ignored, so a command can never fire
again after a restart.

## Sign in
1. Put your Lotus account email in `email` (ideally a second account the car is shared with). Save, start.
2. Open https://zivillian.github.io/lotus2mqtt/ , solve the captcha, copy the result into `captcha`. Save, restart.
3. Lotus emails you a code. Put it in `code`. Save, restart.
4. The log says "signed in". Clear `captcha` and `code`.

## Credits and licence

Based on [zivillian/lotus2mqtt](https://github.com/zivillian/lotus2mqtt), with the fixes from
[YvesHese/lotus2mqtt](https://github.com/YvesHese/lotus2mqtt) and the Home Assistant packaging by
[nxt67](https://github.com/nxt67/ha-lotus2mqtt-addon). Licence unchanged, see `LICENSE`.

Changes in 0.4.0 (13 December 2026): flash/horn commands and the `allow_horn_flash` option.
Changes in 0.5.0 (13 December 2026): the charging, access and probe groups and their options, more comfort
commands; in `lotus2mqtt/src/Commands/RunCommand.cs`, `src/LotusApi/EcloudClient.cs`, `run.sh` and `config.yaml`.
Written with Claude (Anthropic).

Not affiliated with Lotus. Use at your own risk: a command that unlocks the car or opens its windows does so
wherever the car is.

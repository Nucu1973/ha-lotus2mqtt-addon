#!/usr/bin/with-contenv bashio
# The sign-in step also writes its messages to /config/lotus2mqtt/log.yaml so they can be read from Home Assistant.
mkdir -p /homeassistant/lotus2mqtt
echo "# lotus2mqtt log, started $(date -Iseconds)" > /homeassistant/lotus2mqtt/log.yaml

note() { echo "# $(date +%H:%M:%S) $*" >> /homeassistant/lotus2mqtt/log.yaml; }

wait_forever() {
  bashio::log.warning "$1"; note "$1"
  while true; do sleep 3600; done
}

OPTS=/data/options.json
CFG=/data/lotus2mqtt.yml
EMAIL=$(jq -r '.email // ""' $OPTS)
CAPTCHA=$(jq -r '.captcha // ""' $OPTS)
CODE=$(jq -r '.code // ""' $OPTS)
INTERVAL=$(jq -r '.interval // 60' $OPTS)
export LOTUS_ALLOW_CLIMATE=$(jq -r 'if has("allow_climate") then .allow_climate else true end' $OPTS)
export LOTUS_ALLOW_SIGNAL=$(jq -r '.allow_horn_flash // false' $OPTS)
export LOTUS_ALLOW_CHARGING=$(jq -r '.allow_charging // false' $OPTS)
export LOTUS_ALLOW_ACCESS=$(jq -r '.allow_access // false' $OPTS)
export LOTUS_ALLOW_PROBE=$(jq -r '.allow_probe // false' $OPTS)
note "options: email set=$([ -n "$EMAIL" ] && echo yes || echo no), captcha set=$([ -n "$CAPTCHA" ] && echo yes || echo no), code set=$([ -n "$CODE" ] && echo yes || echo no)"

export MQTT_HOST=$(bashio::services mqtt "host")
export MQTT_PORT=$(bashio::services mqtt "port")
export MQTT_USER=$(bashio::services mqtt "username")
export MQTT_PASSWORD=$(bashio::services mqtt "password")
note "MQTT broker: ${MQTT_HOST}:${MQTT_PORT}"

cd /data
/app/lotus2mqtt headless-login -c "$CFG" --email "$EMAIL" --captcha "$CAPTCHA" --code "$CODE" --state /data/code_sent
rc=$?
if [ $rc -ne 0 ]; then
  wait_forever "Waiting for sign-in (step $rc). Change the configuration and restart the add-on."
fi
ALLOWED="comfort: ${LOTUS_ALLOW_CLIMATE}, flash/horn: ${LOTUS_ALLOW_SIGNAL}, charging: ${LOTUS_ALLOW_CHARGING}, locks/windows: ${LOTUS_ALLOW_ACCESS}, probe: ${LOTUS_ALLOW_PROBE}"
note "Signed in. Polling Lotus every ${INTERVAL}s (${ALLOWED})"
bashio::log.info "Polling Lotus every ${INTERVAL}s (${ALLOWED})"
/app/lotus2mqtt run -c "$CFG" -i "$INTERVAL"
rc=$?
note "lotus2mqtt stopped (exit $rc); restarting in 60s"
bashio::log.error "lotus2mqtt stopped (exit $rc); restarting in 60s"
sleep 60
exit $rc

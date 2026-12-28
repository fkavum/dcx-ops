#!/usr/bin/env bash
. "$(dirname "$0")/lib.sh"
flavor=production artifacts=aab workers=8
for arg in "$@"; do case "$arg" in --flavor=*) flavor="${arg#*=}" ;; --artifacts=*) artifacts="${arg#*=}" ;; --workers=*) workers="${arg#*=}" ;; esac; done
name="$(printf '%s' "${flavor:0:1}" | tr a-z A-Z)${flavor:1}"

printf '%sAcme Shop for Android 4.12.0, %s (%s)%s\n' "$bold" "$flavor" "$artifacts" "$off"
if [ -z "${KEYSTORE_PASSWORD:-}" ]; then
  read -rsp "Password of the upload keystore: " KEYSTORE_PASSWORD || fail "no password"
  echo
fi
[ "$KEYSTORE_PASSWORD" != wrong ] || fail "keystore password was incorrect"
echo
say "Starting a Gradle Daemon, $workers workers"; nap 3
tasks=(preBuild generateBuildConfig generateResValues mergeResources processManifest processResources compileKotlin javaPreCompile compileJavaWithJavac mergeDexRelease lintVitalAnalyze mergeNativeLibs stripDebugSymbols minifyWithR8 shrinkResources optimizeResources)
modules=(core:network core:ui feature:cart feature:checkout feature:search app)
done=0 all=$(( ${#tasks[@]} * ${#modules[@]} ))
for module in "${modules[@]}"; do
  for task in "${tasks[@]}"; do
    done=$(( done + 1 ))
    state=; (( RANDOM % 4 == 0 )) && state="$dim UP-TO-DATE$off"
    printf '%s<%3d%%>%s > Task :%s:%s%s%s\n' "$dim" $(( done * 100 / all )) "$off" "$module" "$task" "$name" "$state"
    case "$task" in compileKotlin) sleep 2.4 ;; minifyWithR8) sleep 3 ;; *) sleep 0.55 ;; esac
  done
  [ "$module" != feature:checkout ] || printf "%sw: PaymentScreen.kt:77:21 'onBackPressed(): Unit' is deprecated%s\n" "$yellow" "$off"
done
printf '\n%sBUILD SUCCESSFUL%s in %dm %ds\n%d actionable tasks\n' "$bold$green" "$off" $(( SECONDS / 60 )) $(( SECONDS % 60 )) "$all"
IFS=, read -ra kinds <<< "$artifacts"
for kind in "${kinds[@]}"; do ok "app/build/outputs/acme-shop-$flavor-4.12.0.$kind ($(( 21 + RANDOM % 20 )).$(( RANDOM % 9 )) MB)"; done

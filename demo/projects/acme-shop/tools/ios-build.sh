#!/usr/bin/env bash
# Runs on the build Mac inside screen. Asks for the keychain password, unless KEYCHAIN_PASSWORD has it.
. "$(dirname "$0")/lib.sh"
version=4.12.0 lane=testflight clean=
for arg in "$@"; do case "$arg" in --version=*) version="${arg#*=}" ;; --lane=*) lane="${arg#*=}" ;; --clean) clean=1 ;; esac; done
number=$(( $(date +%s) / 600 % 100000 ))

printf '%sAcme Shop for iOS %s (%s), %s%s\n' "$bold" "$version" "$number" "$lane" "$off"
step "Checking the tools"
ok "Xcode 16.2 (16C5032a)"; nap; ok "CocoaPods 1.16.2"; nap; ok "fastlane 2.226.0"; nap
step "Unlocking the keychain"
password="${KEYCHAIN_PASSWORD:-}"
if [ -z "$password" ]; then
  read -rsp "    Password for the login keychain: " password || fail "no password"
  echo
fi
nap 0.8
[ -n "$password" ] && [ "$password" != wrong ] || fail "security: SecKeychainUnlockKeychain: The user name or passphrase you entered is not correct." 51
ok "login.keychain-db is unlocked for 3600 s"
ok "Apple Distribution: Acme Shop Ltd (TEAM123456)"

step "Getting the sources"
say "From github.com:acme-example/acme-shop"; nap; say " * branch            main       -> FETCH_HEAD"; nap; ok "HEAD is now at 9f2c1ab Checkout: remember the last address"
[ -z "$clean" ] || { step "Cleaning"; bar "DerivedData" 2; }

step "Installing pods"
for pod in "Alamofire 5.10.2" "Kingfisher 8.1.3" "SnapKit 5.7.1" "Stripe 24.1.0" "Sentry 8.42.0" "lottie-ios 4.5.0"; do say "Using $pod"; nap 0.35; done
ok "Pod installation complete! 6 dependencies from the Podfile, 14 pods in all."

step "Archiving (Release, arm64)"
files=(CartView CartViewModel CheckoutView CheckoutViewModel AddressForm PaymentSheet ApplePayButton OrderList OrderDetail ProductCard ProductGrid ProductDetail SearchBar SearchResults CategoryList WishlistStore SessionStore ApiClient ApiError ImageCache PushRegistration DeepLinkRouter AnalyticsClient FeatureFlags LoginView ProfileView SettingsView ReviewList StarRating VoucherField)
total=300
for (( i = 1; i <= total; i++ )); do
  file="${files[i % ${#files[@]}]}"
  printf '%s[%3d/%d]%s Compiling %s.swift\n' "$dim" "$i" "$total" "$off" "$file"
  (( i == 61 )) && warn "ImageCache.swift:88:17: variable 'request' was never mutated; consider changing to 'let'"
  (( i == 187 )) && warn "PushRegistration.swift:41:9: 'alert' was deprecated in iOS 14.0"
  (( i % 9 )) && sleep 0.22 || sleep 0.9
done
say "Linking AcmeShop"; nap 2
say "CodeSign AcmeShop.app"; nap 1.5
ok "Archive Succeeded: build/AcmeShop.xcarchive"

step "Exporting"
bar "AcmeShop.ipa" 6
ok "build/AcmeShop-$version-$number.ipa (48.3 MB)"
if [ "$lane" = testflight ]; then
  step "Uploading to TestFlight"
  bar "Upload" 14
  ok "Build $number is processing in App Store Connect"
fi
took "The iOS app is built"

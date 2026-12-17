# ObdScanner

Run:  dotnet run
Windows exe:  dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true

## Car coding
Needs an ELM327 adapter on a CAN car. Config + backups live in the folder shown in Settings.
coding.json is created on first run. Add modules and recipes yourself, for example:

{
  "Modules": [ { "Name": "Central electrics (09)", "Request": "70E", "Response": "778", "Did": "0600" } ],
  "Recipes": [ { "Name": "My recipe", "Module": "Central electrics (09)", "Byte": 4, "Bit": 2, "Value": 1, "Note": "where you found it" } ]
}

Get byte/bit values from the label file or documented coding for YOUR module and software version. The starter CAN IDs are unverified.
Not supported: security-access (login) modules, VW TP2.0 cars, adaptations, basic settings, output tests.

## J2534 devices (e.g. Launch "J2534 ECU Programming & Coding Scan Tool")
Windows only. Install the device's J2534 driver, then pick "J2534 device (Windows)", type part of the device name
(or the full path to the driver .dll) and Connect. "List serial ports" lists installed J2534 drivers.
Most J2534 drivers are 32-bit, so build the Windows app as x86:
  dotnet publish -c Release -r win-x86 --self-contained -p:PublishSingleFile=true
Works for standard OBD-II and UDS coding. ECU flashing/reprogramming is NOT implemented.

## Module scan, services, battery, graph
- Module scan: probes CAN request IDs 0x700-0x7E7 (+8 and +0x6A response pairings) with TesterPresent; shows found modules, a simple map,
  ID data, and per-module read/clear faults (UDS 19 02 / 14). The map is flat (one bus); real per-bus topology is not decoded.
- Services page runs recipes from services.json (folder shown in Settings), e.g.
  { "Services": [ { "Name": "My reset", "Warning": "...", "RequestId": "7E0", "ResponseId": "7E8",
      "Steps":   [ { "Send": "10 03", "Expect": "50" }, { "Send": "31 01 FF 00", "Expect": "71", "DelayMs": 500 } ],
      "Finally": [ { "Send": "10 01" } ] } ] }
  No manufacturer-specific resets are shipped: add only sequences you have verified for your car.

## Security Gateway (SGW) access, e.g. 2018+ VW/Audi/Skoda/SEAT
The app has no SGW bypass built in. Two different things are often called this:
- A hardware bypass cable/dongle that sits between the car and the adapter. That's a separate piece of hardware
  you buy and plug in; this app can't add or replace it.
- UDS security access (service 0x27: request seed, compute key, send key) to unlock a module for writing.
  This is already usable from the Services page: a recipe's Steps can send "27 01" (request seed), read the seed
  from the logged reply, then send "27 02 <your key bytes>". This app does NOT compute seed-to-key for you —
  that algorithm is manufacturer-proprietary. Only use a key you're licensed to use (e.g. from your own
  dealer-level tool or documentation for your car).

## Airbag (SRS) module: reading vs. clearing
Reading airbag fault codes and crash/deployment data works the same way as any other module: Module scan page,
then "Read faults" on the SRS module (or a Services recipe using UDS 0x19 / 0x14 on its CAN ID).
Clearing airbag crash-data memory is NOT shipped as a built-in button. Be aware that:
- Clearing a code without fixing the underlying fault leaves the airbag system non-functional with no warning.
- Crash-event ("EDR") data clearing before a resale can be viewed as concealing safety-relevant history and may
  be restricted by local law. This app will run it only as an explicit services.json recipe you supply yourself.

## Engine hours / idle / driving time
Dashboard and live graph include PIDs 0x1F (run time since start), 0x4E (time since codes cleared),
0x4D (time run with MIL on) and 0x31 (distance since codes cleared). There's no separate persistent
"idle vs driving time" counter — that would need the app running continuously and logging, which the
CSV recording feature can be used for (filter by vehicle speed = 0 afterwards in a spreadsheet).

## Custom dashboard
Settings page has per-gauge show/hide checkboxes; the choice is saved.

## Reports (Settings -> Vehicle info -> Generate report)
Pulls VIN, readiness, stored/pending/permanent codes, freeze frame and the last module scan into one
text file saved under the app's data folder, and shows it in the Vehicle info page.

## Adapter / pass-through compatibility
| Adapter type                        | macOS | Windows | Protocols covered |
|--------------------------------------|:---:|:---:|---|
| ELM327 Wi-Fi                         | yes | yes | CAN, K-line, J1850 (adapter-dependent) |
| ELM327 Bluetooth Classic / USB       | yes | yes | same |
| ELM327 Bluetooth LE                  | no  | no  | not implemented yet |
| Raw K-line cable (FTDI "KKL")        | yes | yes | ISO 9141-2, KWP2000 |
| J2534 pass-thru (e.g. Launch, Autel, Bosch, OBDLink) | no  | yes | CAN / ISO 15765, via the device's own driver |
OBDLink- and STN1100-family adapters speak the same AT-command set as ELM327 and work in ELM327 mode;
their extra proprietary commands (e.g. faster multiplexing) aren't used.

## Compared to OBDAI, OBD Auto Doctor, OBDwiz
These Windows OBD2 tools cover live data, DTC read/clear, freeze frame and basic graphs/logging — this app
already covers that ground (Dashboard, Live graph, Trouble codes, Vehicle info, recording). What they add
that this app does not: OBDwiz's vehicle-specific DTC database license, OBD Auto Doctor's curated car-specific
PID presets and built-in cost-to-fix estimates, and OBDAI's AI-written repair explanations — all closed,
licensed data sets this project doesn't have access to.

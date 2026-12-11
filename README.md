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
# obd-app-windows

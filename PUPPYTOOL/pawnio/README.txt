IntelMSR.bin and AMDFamily17.bin are the signed modules from PawnIO.Modules 0.2.9 by namazso
(https://github.com/namazso/PawnIO.Modules), LGPL-2.1 (see COPYING), unmodified - the same files
TraySense embeds. PUPPYTOOL loads them into the PawnIO driver to READ the CPU temperature and
energy counters, and checks their SHA-256 before loading:
  IntelMSR.bin     5bfda87500160076158befc77300f81a388d72b11df2c794a3939ebe66777098
  AMDFamily17.bin  099dc01d6db97ea997fec4a461e191cc64b9d7ce47c9d2153c451c56c2adcf50

LpcIO.bin is the signed module from PawnIO.Modules 0.2.11 (the copy LibreHardwareMonitor ships),
unmodified. The Hardware Hub uses it to READ the motherboard's ITE Super I/O chip (fan speeds,
temperatures, Vcore). It never writes fan or voltage registers - only the chip's documented
config-mode entry/exit sequence needed to find the sensor block.
  LpcIO.bin        b3896a1cab0d808fca31fe2ebcae045d59dac690da87b17c858bb8da357eb45e

IntelMCHBAR.bin (memory timings) is not shipped here: the Hardware Hub downloads it from the
official PawnIO.Modules release on GitHub when you ask for memory timings. PawnIO itself refuses
any module that isn't signed by its author, and that module can only READ memory-controller
registers (see its source, IntelMCHBAR.p).

SmbusI801.bin is the signed module from PawnIO.Modules 0.2.11 (LibreHardwareMonitor's copy), unmodified.
The Hardware Hub uses it only to READ the DDR5 modules' temperature sensors (SPD5118 register MR49:MR50,
SMBus read-word at 0x50-0x57). It never writes to the SMBus.
  SmbusI801.bin    a0f7d066e7efda28c0e754c1f52dbd8dc280d388ba8575b514a80cb67490530c

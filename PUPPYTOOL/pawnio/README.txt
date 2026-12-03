IntelMSR.bin and AMDFamily17.bin are the signed modules from PawnIO.Modules 0.2.9 by namazso
(https://github.com/namazso/PawnIO.Modules), LGPL-2.1 (see COPYING), unmodified - the same files
TraySense embeds. PUPPYTOOL loads them into the PawnIO driver to READ the CPU temperature and
energy counters, and checks their SHA-256 before loading:
  IntelMSR.bin     5bfda87500160076158befc77300f81a388d72b11df2c794a3939ebe66777098
  AMDFamily17.bin  099dc01d6db97ea997fec4a461e191cc64b9d7ce47c9d2153c451c56c2adcf50

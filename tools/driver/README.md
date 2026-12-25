# VB-CABLE driver package

`VBCABLE_Driver_Pack43.zip` is the original, unmodified package from
<https://vb-audio.com/Cable/>. Tether carries it so the one-time microphone
setup needs no internet: the Tablet microphone card opens the package folder
and the person runs the official setup as administrator.

VB-CABLE is donationware by Vincent Burel (VB-Audio). Its licence allows the
package to be copied and given away as is, without modification. It does not
allow Tether to install it silently inside its own setup, so Tether never runs
the installer itself.

After the driver is installed and Windows restarts, Tether finds the playback
device `CABLE Input` and offers it as **PC microphone** in the Tablet
microphone card. Every program then chooses `CABLE Output` as its microphone.

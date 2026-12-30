# SpinCounter

Count chair spins with a Windows DirectShow camera, including iVCam or OBS Virtual Camera. Requires FFmpeg and the .NET 8 Desktop Runtime.

1. Open **SpinCounter.exe**, select your camera and click **Connect**.
2. Draw a box around your upper body and chair. Sit in the middle, facing the camera.
3. Click **Calibrate**. After the countdown, turn once in about five seconds. Face forward and hold still until calibration ends.
4. Click **Start counting** and spin in either direction.

A turn counts at **90%** of the learned motion. Return to the center and face the camera to start the next turn.

Recalibrate after reconnecting or moving the camera. No video is saved.

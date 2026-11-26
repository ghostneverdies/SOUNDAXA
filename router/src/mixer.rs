use std::collections::VecDeque;

pub const RATE: usize = 48_000;
pub const FRAMES: usize = 480;
pub type Frame = [f32; 2];

// A bounded stereo FIFO. Each consumer follows its own hardware clock. A small
// adaptive rate correction keeps independent devices from accumulating delay.
pub struct AudioQueue {
    frames: VecDeque<Frame>,
    phase: f64,
    rate: f64,
    primed: bool,
    previous: Frame,
    recovery: usize,
}

impl AudioQueue {
    pub fn new(rate: u32) -> Self {
        Self {
            frames: VecDeque::with_capacity(rate as usize * 60 / 1000),
            phase: 0.,
            rate: rate as f64,
            primed: false,
            previous: [0.; 2],
            recovery: 0,
        }
    }

    pub fn push(&mut self, frame: Frame) {
        if self.frames.len() >= self.rate as usize * 60 / 1000 {
            self.frames.pop_front();
            self.phase = 0.;
        }
        self.frames.push_back(frame.map(clean));
    }

    pub fn read(&mut self, destination_rate: u32) -> Frame {
        let target = self.rate * 0.015;
        // Recover immediately after a stalled consumer instead of playing old
        // audio for seconds while clock correction slowly drains the backlog.
        if self.frames.len() > (self.rate * 0.04) as usize {
            let keep = (self.rate * 0.02) as usize;
            self.frames.drain(..self.frames.len() - keep);
            self.phase = 0.;
            self.recovery = (destination_rate / 500).max(1) as usize;
        }
        if !self.primed {
            if self.frames.len() < target as usize {
                return [0.; 2];
            }
            self.primed = true;
        }
        if self.frames.len() < 2 {
            self.primed = false;
            self.phase = 0.;
            self.previous = [0.; 2];
            return self.previous;
        }
        let a = self.frames[0];
        let b = self.frames[1];
        let mut frame = [0, 1].map(|c| a[c] + (b[c] - a[c]) * self.phase as f32);
        if self.recovery > 0 {
            frame = [0, 1].map(|c| self.previous[c] + (frame[c] - self.previous[c]) / self.recovery as f32);
            self.recovery -= 1;
        }
        self.previous = frame;
        let correction =
            ((self.frames.len() as f64 - target) / self.rate * 0.05).clamp(-0.005, 0.005);
        self.phase += self.rate / destination_rate.max(1) as f64 * (1. + correction);
        while self.phase >= 1. && !self.frames.is_empty() {
            self.frames.pop_front();
            self.phase -= 1.;
        }
        frame
    }
}

pub fn clean(value: f32) -> f32 {
    if value.is_finite() {
        value
    } else {
        0.
    }
}

#[derive(Clone, Copy)]
pub struct Levels {
    pub broadcast: f32,
    pub listening: f32,
    pub microphone: f32,
    pub hear_sounds: bool,
    pub hear_mic: bool,
    pub mic_enabled: bool,
    pub noise_cancellation: bool,
    pub echo_cancellation: bool,
}

impl Default for Levels {
    fn default() -> Self {
        Self {
            broadcast: 0.8,
            listening: 0.8,
            microphone: 1.,
            hear_sounds: true,
            hear_mic: false,
            mic_enabled: false,
            noise_cancellation: false,
            echo_cancellation: false,
        }
    }
}

#[derive(Default)]
pub struct Mixer {
    previous: [f32; 4],
}

impl Mixer {
    pub fn mix(
        &mut self,
        sounds: &[f32],
        mic: &[Frame],
        levels: Levels,
        broadcast: &mut [Frame],
        monitor: &mut [Frame],
    ) -> [f32; 3] {
        let target = [
            levels.broadcast,
            if levels.mic_enabled {
                levels.microphone
            } else {
                0.
            },
            if levels.hear_sounds {
                levels.listening
            } else {
                0.
            },
            if levels.hear_mic && levels.mic_enabled {
                levels.listening
            } else {
                0.
            },
        ];
        let count = broadcast
            .len()
            .min(monitor.len())
            .min(mic.len())
            .min(sounds.len() / 2);
        let mut peaks = [0f32; 3];
        for i in 0..count {
            let t = (i + 1) as f32 / count as f32;
            let gain = [0, 1, 2, 3].map(|j| self.previous[j] + (target[j] - self.previous[j]) * t);
            for c in 0..2 {
                let sound = clean(sounds[i * 2 + c]);
                let voice = clean(mic[i][c]) * gain[1];
                let out = sound * gain[0] + voice;
                let local = sound * gain[2] + voice * gain[3];
                broadcast[i][c] = out.clamp(-1., 1.);
                monitor[i][c] = local.clamp(-1., 1.);
                peaks[0] = peaks[0].max(out.abs());
                peaks[1] = peaks[1].max(local.abs());
                peaks[2] = peaks[2].max(voice.abs());
            }
        }
        self.previous = target;
        peaks
    }
}

#[cfg(test)]
#[path = "mixer_tests.rs"]
mod tests;

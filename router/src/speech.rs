use crate::mixer::{clean, Frame, FRAMES, RATE};
use sonora::config::{EchoCanceller, HighPassFilter, NoiseSuppression, NoiseSuppressionLevel};
use sonora::{AudioProcessing, Config, StreamConfig};
use std::panic::{catch_unwind, AssertUnwindSafe};

pub struct SpeechProcessor {
    processor: Option<AudioProcessing>,
    options: (bool, bool),
    failed: bool,
    input: [f32; FRAMES],
    reference: [f32; FRAMES],
    output: [f32; FRAMES],
    render_discard: [f32; FRAMES],
}

impl Default for SpeechProcessor {
    fn default() -> Self {
        Self {
            processor: None,
            options: (false, false),
            failed: false,
            input: [0.; FRAMES],
            reference: [0.; FRAMES],
            output: [0.; FRAMES],
            render_discard: [0.; FRAMES],
        }
    }
}

impl SpeechProcessor {
    pub fn reset(&mut self) {
        *self = Self::default();
    }

    pub fn process(
        &mut self,
        microphone: &mut [Frame; FRAMES],
        reference: &[Frame; FRAMES],
        noise: bool,
        echo: bool,
    ) -> Result<(), String> {
        let options = (noise, echo);
        if options != self.options {
            self.options = options;
            self.processor = None;
            self.failed = false;
        }
        if (!noise && !echo) || self.failed {
            return Ok(());
        }
        let result = catch_unwind(AssertUnwindSafe(|| -> Result<(), String> {
            if self.processor.is_none() {
                let config = Config {
                    echo_canceller: echo.then(EchoCanceller::default),
                    noise_suppression: noise.then(|| NoiseSuppression {
                        level: NoiseSuppressionLevel::High,
                        ..Default::default()
                    }),
                    high_pass_filter: Some(HighPassFilter::default()),
                    ..Default::default()
                };
                self.processor = Some(
                    AudioProcessing::builder()
                        .config(config)
                        .capture_config(StreamConfig::new(RATE as u32, 1))
                        .render_config(StreamConfig::new(RATE as u32, 1))
                        .build(),
                );
            }
            for i in 0..FRAMES {
                self.input[i] = (clean(microphone[i][0]) + clean(microphone[i][1])) * 0.5;
                self.reference[i] = (clean(reference[i][0]) + clean(reference[i][1])) * 0.5;
            }
            let processor = self.processor.as_mut().unwrap();
            if echo {
                processor
                    .process_render_f32(&[&self.reference], &mut [&mut self.render_discard])
                    .map_err(|e| format!("{e:?}"))?;
                processor
                    .set_stream_delay_ms(0)
                    .map_err(|e| format!("{e:?}"))?;
            }
            processor
                .process_capture_f32(&[&self.input], &mut [&mut self.output])
                .map_err(|e| format!("{e:?}"))?;
            Ok(())
        }));
        match result {
            Ok(Ok(())) => {
                for (frame, sample) in microphone.iter_mut().zip(self.output) {
                    *frame = [clean(sample); 2];
                }
                Ok(())
            }
            error => {
                self.processor = None;
                self.failed = true;
                Err(format!(
                    "Microphone processing was bypassed after an error: {error:?}"
                ))
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::mixer::{Levels, Mixer};

    fn random(seed: &mut u32) -> f32 {
        *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
        (*seed as f64 / u32::MAX as f64 * 2. - 1.) as f32
    }

    #[test]
    fn disabled_processing_is_an_exact_stereo_bypass_after_toggle() {
        let mut processor = SpeechProcessor::default();
        let original = [[0.125, -0.25]; FRAMES];
        let mut mic = original;
        processor
            .process(&mut mic, &[[0.; 2]; FRAMES], true, false)
            .unwrap();
        mic = original;
        processor
            .process(&mut mic, &[[0.; 2]; FRAMES], false, false)
            .unwrap();
        assert_eq!(mic, original);
        assert!(processor.processor.is_none());
    }

    #[test]
    fn stationary_background_noise_is_reduced() {
        let mut processor = SpeechProcessor::default();
        let mut seed = 7;
        let mut before = 0.;
        let mut after = 0.;
        for block in 0..500 {
            let mut mic = [[0.; 2]; FRAMES];
            for frame in &mut mic {
                *frame = [random(&mut seed) * 0.02; 2];
            }
            if block > 300 {
                before += mic.iter().map(|f| f[0] as f64 * f[0] as f64).sum::<f64>();
            }
            processor
                .process(&mut mic, &[[0.; 2]; FRAMES], true, false)
                .unwrap();
            assert!(mic.iter().flatten().all(|s| s.is_finite()));
            if block > 300 {
                after += mic.iter().map(|f| f[0] as f64 * f[0] as f64).sum::<f64>();
            }
        }
        eprintln!("Noise energy ratio: {}", after / before);
        assert!(
            after < before * 0.25,
            "Stationary noise should drop by at least 6 dB"
        );
    }

    #[test]
    fn cancels_delayed_speaker_echo_using_reference() {
        let mut processor = SpeechProcessor::default();
        let mut seed = 99;
        let mut history = vec![[0.; FRAMES]; 12];
        let mut before = 0.;
        let mut after = 0.;
        for block in 0..1200 {
            let mut reference = [[0.; 2]; FRAMES];
            let mut mic = reference;
            for i in 0..FRAMES {
                reference[i] = [random(&mut seed) * 0.15; 2];
                mic[i] = [history[(block + 12 - 6) % 12][i] * 0.55
                    + history[(block + 12 - 9) % 12][i] * 0.15; 2];
            }
            history[block % 12] = reference.map(|f| f[0]);
            if block > 900 {
                before += mic.iter().map(|f| f[0] as f64 * f[0] as f64).sum::<f64>();
            }
            processor
                .process(&mut mic, &reference, false, true)
                .unwrap();
            assert!(mic.iter().flatten().all(|s| s.is_finite()));
            if block > 900 {
                after += mic.iter().map(|f| f[0] as f64 * f[0] as f64).sum::<f64>();
            }
        }
        eprintln!("Echo energy ratio: {}", after / before);
        assert!(
            after < before * 0.25,
            "Delayed speaker echo should drop by at least 6 dB"
        );
    }

    #[test]
    fn playback_stays_identical_with_microphone_processing_enabled() {
        let sound = std::array::from_fn::<_, { FRAMES * 2 }, _>(|i| (i as f32 * 0.1).sin() * 0.2);
        let settings = Levels {
            broadcast: 1.,
            listening: 1.,
            mic_enabled: false,
            ..Levels::default()
        };
        let mut dry = Mixer::default();
        let mut wet = Mixer::default();
        let mut processor = SpeechProcessor::default();
        for _ in 0..20 {
            let mut mic = [[0.; 2]; FRAMES];
            processor
                .process(&mut mic, &[[0.; 2]; FRAMES], true, true)
                .unwrap();
            let mut a = [[0.; 2]; FRAMES];
            let mut b = a;
            let mut x = a;
            let mut y = a;
            dry.mix(&sound, &[[0.; 2]; FRAMES], settings, &mut a, &mut x);
            wet.mix(&sound, &mic, settings, &mut b, &mut y);
            assert_eq!(a, b);
            assert_eq!(x, y);
        }
    }

    #[test]
    fn timestamp_alignment_cancels_echo_across_device_rates_and_callback_delays() {
        use crate::devices::{sample_time, CaptureQueue};

        use std::time::Duration;
        let origin = Duration::from_secs(1);
        let mut seed = 17;
        let source: Vec<f32> = (0..RATE * 13).map(|_| random(&mut seed) * 0.1).collect();
        let mut microphone = CaptureQueue::new(44_100);
        let mut render = CaptureQueue::new(48_000);
        let mut cursor = None;
        let mut processor = SpeechProcessor::default();
        let mut before = 0.;
        let mut after = 0.;
        let mut aligned = 0;
        for block in 0..1200usize {
            let start = origin
                .checked_add(Duration::from_millis(block as u64 * 10))
                .unwrap();
            for i in 0..441 {
                let position =
                    block as f64 * FRAMES as f64 + i as f64 * RATE as f64 / 44_100. - 2880.;
                let value = if position < 0. {
                    0.
                } else {
                    let n = position as usize;
                    let phase = (position - n as f64) as f32;
                    (source[n] + (source[n + 1] - source[n]) * phase) * 0.5
                };
                microphone.push(sample_time(start, i, 44_100), [value; 2]);
            }
            if block >= 8 {
                let start = origin
                    .checked_add(Duration::from_millis((block - 8) as u64 * 10))
                    .unwrap();
                for i in 0..FRAMES {
                    render.push(
                        sample_time(start, i, 48_000),
                        [source[(block - 8) * FRAMES + i]; 2],
                    );
                }
            }
            let mut mic = [[0.; 2]; FRAMES];
            let mut reference = mic;
            if !CaptureQueue::align(
                &mut microphone,
                &mut render,
                &mut cursor,
                &mut mic,
                &mut reference,
            ) {
                continue;
            }
            aligned += 1;
            if block > 900 {
                before += mic.iter().map(|f| f[0] as f64 * f[0] as f64).sum::<f64>();
            }
            processor
                .process(&mut mic, &reference, false, true)
                .unwrap();
            if block > 900 {
                after += mic.iter().map(|f| f[0] as f64 * f[0] as f64).sum::<f64>();
            }
        }
        eprintln!("Aligned echo energy ratio: {}", after / before);
        assert!(
            aligned > 1150,
            "Steady capture must not repeatedly reset the echo canceller"
        );
        assert!(
            after < before * 0.25,
            "Timestamp alignment must preserve correlation across different device rates"
        );
    }

    #[test]
    fn echo_cancellation_preserves_voice_without_speaker_echo() {
        let mut processor = SpeechProcessor::default();
        let mut before = 0.;
        let mut after = 0.;
        for block in 0..200 {
            let mut mic =
                std::array::from_fn(|i| [((block * FRAMES + i) as f32 * 0.13).sin() * 0.1; 2]);
            if block > 100 {
                before += mic.iter().map(|f| f[0] as f64 * f[0] as f64).sum::<f64>();
            }
            processor
                .process(&mut mic, &[[0.; 2]; FRAMES], false, true)
                .unwrap();
            if block > 100 {
                after += mic.iter().map(|f| f[0] as f64 * f[0] as f64).sum::<f64>();
            }
        }
        assert!(
            after > before * 0.75,
            "Voice must not be muted when speaker playback is silent"
        );
    }
}

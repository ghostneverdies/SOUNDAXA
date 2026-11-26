use super::*;

fn render(levels: Levels) -> (Frame, Frame) {
    let mut mixer = Mixer::default();
    let mut broadcast = [[0.; 2]; FRAMES];
    let mut monitor = broadcast;
    for _ in 0..2 {
        mixer.mix(
            &[0.1; FRAMES * 2],
            &[[0.2; 2]; FRAMES],
            levels,
            &mut broadcast,
            &mut monitor,
        );
    }
    (broadcast[FRAMES - 1], monitor[FRAMES - 1])
}

#[test]
fn broadcast_does_not_change_microphone_or_listening() {
    let settings = Levels {
        broadcast: 0.,
        listening: 1.,
        mic_enabled: true,
        ..Levels::default()
    };
    let (a, local) = render(settings);
    let (b, local2) = render(Levels {
        broadcast: 2.,
        ..settings
    });
    assert!((a[0] - 0.2).abs() < 0.0001);
    assert!((b[0] - 0.4).abs() < 0.0001);
    assert_eq!(local, local2);
    assert!((local[0] - 0.1).abs() < 0.0001);
}

#[test]
fn monitoring_does_not_change_broadcast() {
    let settings = Levels {
        mic_enabled: true,
        ..Levels::default()
    };
    let (a, _) = render(settings);
    let (b, local) = render(Levels {
        listening: 0.,
        hear_mic: true,
        ..settings
    });
    assert_eq!(a, b);
    assert_eq!(local, [0.; 2]);
}

#[test]
fn microphone_and_monitoring_switches_are_independent() {
    let (a, local) = render(Levels {
        broadcast: 1.,
        listening: 1.,
        hear_sounds: false,
        hear_mic: true,
        mic_enabled: true,
        ..Levels::default()
    });
    assert!((a[0] - 0.3).abs() < 0.0001 && (local[0] - 0.2).abs() < 0.0001);
    let (b, local2) = render(Levels {
        broadcast: 1.,
        hear_sounds: false,
        hear_mic: true,
        mic_enabled: false,
        ..Levels::default()
    });
    assert!((b[0] - 0.1).abs() < 0.0001);
    assert_eq!(local2, [0.; 2]);
}

#[test]
fn bounded_queue_handles_rates_underruns_and_bad_samples() {
    let mut queue = AudioQueue::new(44_100);
    for _ in 0..44_100 {
        queue.push([0.25, f32::NAN]);
    }
    assert!(queue.frames.len() <= 44_100 * 60 / 1000);
    let first = queue.read(48_000);
    assert!(first[0] > 0. && first[0] <= 0.25 && first[1] == 0.);
    for _ in 0..48_000 {
        let frame = queue.read(48_000);
        assert!(frame.iter().all(|x| x.is_finite()));
    }
    assert_eq!(queue.read(48_000), [0.; 2]);
}

#[test]
fn gain_ramps_and_clipping_keep_output_finite() {
    let mut mixer = Mixer::default();
    let mut broadcast = [[0.; 2]; FRAMES];
    let mut monitor = broadcast;
    mixer.mix(
        &[0.8; FRAMES * 2],
        &[[0.8; 2]; FRAMES],
        Levels {
            broadcast: 2.,
            mic_enabled: true,
            ..Levels::default()
        },
        &mut broadcast,
        &mut monitor,
    );
    assert!(broadcast[0][0] < 0.01);
    assert_eq!(broadcast[FRAMES - 1][0], 1.);
    assert!(broadcast
        .iter()
        .flatten()
        .all(|x| x.is_finite() && x.abs() <= 1.));
}

#[test]
fn stalled_consumers_resume_recent_audio_without_a_long_backlog() {
    for rate in [44_100, 48_000, 96_000] {
        let mut queue = AudioQueue::new(rate);
        for frame in 0..rate {
            queue.push([frame as f32 / rate as f32; 2]);
        }
        for _ in 0..96 {
            queue.read(48_000);
        }
        assert!(queue.read(48_000)[0] > 0.97);
        assert!(queue.frames.len() <= rate as usize * 20 / 1000);
        assert!(queue.frames.len() > rate as usize * 15 / 1000);
    }
}

#[test]
fn short_packet_gaps_do_not_discard_audio() {
    let mut queue = AudioQueue::new(48_000);
    for _ in 0..960 {
        queue.push([0.25; 2]);
    }
    for _ in 0..480 {
        assert_eq!(queue.read(48_000), [0.25; 2]);
    }
    for _ in 0..480 {
        queue.push([0.5; 2]);
    }
    for _ in 0..480 {
        assert!(queue.read(48_000)[0] >= 0.25);
    }
    assert!(queue.read(48_000)[0] > 0.49);
}

#[test]
fn echo_alignment_catches_up_after_a_mixer_stall() {
    use crate::devices::{sample_time, CaptureQueue};
    let origin = std::time::Duration::from_secs(1);
    let mut mic = CaptureQueue::new(48_000);
    let mut render = CaptureQueue::new(48_000);
    let mut cursor = Some(origin);
    for i in 0..12_000 {
        let at = sample_time(origin, i, 48_000);
        let frame = [i as f32 / 48_000.; 2];
        mic.push(at, frame);
        render.push(at, frame);
    }
    let mut input = [[0.; 2]; FRAMES];
    let mut reference = input;
    assert!(CaptureQueue::align(
        &mut mic,
        &mut render,
        &mut cursor,
        &mut input,
        &mut reference
    ));
    assert!(
        input[0][0] > 0.21,
        "AEC must resume recent packets rather than retaining 250 ms of delay"
    );
    assert_eq!(input, reference);
}

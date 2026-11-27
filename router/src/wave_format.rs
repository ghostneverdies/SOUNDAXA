use windows::{
    core::{Error, Result, GUID},
    Win32::{
        Foundation::E_OUTOFMEMORY,
        Media::Audio::{IAudioClient, WAVEFORMATEX, WAVEFORMATEXTENSIBLE},
        System::Com::{CoTaskMemAlloc, CoTaskMemFree},
    },
};

pub struct WaveFormat {
    pub raw: *mut WAVEFORMATEX,
    pub channels: usize,
    pub rate: u32,
    pub bytes: usize,
    pub floating: bool,
}
impl WaveFormat {
    pub unsafe fn from_raw(raw: *mut WAVEFORMATEX) -> Result<Self> {
        if raw.is_null() {
            return Err(Error::from_hresult(E_OUTOFMEMORY));
        }
        let base = raw.read_unaligned();
        let mut format = Self {
            raw,
            channels: base.nChannels as usize,
            rate: base.nSamplesPerSec,
            bytes: base.wBitsPerSample as usize / 8,
            floating: false,
        };
        let tag = if base.wFormatTag == 0xfffe && base.cbSize >= 22 {
            let extended = (raw as *const WAVEFORMATEXTENSIBLE).read_unaligned();
            let subtype = extended.SubFormat;
            if subtype == GUID::from_u128(0x00000003_0000_0010_8000_00aa00389b71) {
                3
            } else if subtype == GUID::from_u128(0x00000001_0000_0010_8000_00aa00389b71) {
                1
            } else {
                0
            }
        } else {
            base.wFormatTag
        };
        format.floating = tag == 3;
        let bits = base.wBitsPerSample;
        if format.channels == 0
            || format.channels > 32
            || format.rate == 0
            || base.nBlockAlign as usize != format.channels * format.bytes
            || !(tag == 1 && [8, 16, 24, 32].contains(&bits)
                || tag == 3 && [32, 64].contains(&bits))
        {
            return Err(Error::new(
                windows::core::HRESULT(0x88890008u32 as i32),
                "Unsupported WASAPI mix format",
            ));
        }
        Ok(format)
    }

    pub unsafe fn default_48k() -> Result<Self> {
        let size = std::mem::size_of::<WAVEFORMATEXTENSIBLE>();
        let raw = CoTaskMemAlloc(size) as *mut WAVEFORMATEXTENSIBLE;
        if raw.is_null() {
            return Err(Error::from_hresult(E_OUTOFMEMORY));
        }
        std::ptr::write_bytes(raw.cast::<u8>(), 0, size);
        (*raw).Format.wFormatTag = 0xfffe;
        (*raw).Format.nChannels = 2;
        (*raw).Format.nSamplesPerSec = 48_000;
        (*raw).Format.wBitsPerSample = 32;
        (*raw).Format.nBlockAlign = 8;
        (*raw).Format.nAvgBytesPerSec = 48_000 * 8;
        (*raw).Format.cbSize = (size - std::mem::size_of::<WAVEFORMATEX>()) as u16;
        (*raw).Samples.wValidBitsPerSample = 32;
        (*raw).dwChannelMask = 3; // stereo
        (*raw).SubFormat = GUID::from_u128(0x00000003_0000_0010_8000_00aa00389b71); // IEEE float
        Self::from_raw(raw as *mut WAVEFORMATEX)
    }

    pub unsafe fn mix(client: &IAudioClient) -> Result<Self> {
        let raw = client.GetMixFormat()?;
        Self::from_raw(raw)
    }

    pub unsafe fn read(&self, data: *const u8, sample: usize) -> f32 {
        let p = data.add(sample * self.bytes);
        let value = match (self.floating, self.bytes) {
            (true, 4) => p.cast::<f32>().read_unaligned(),
            (true, 8) => p.cast::<f64>().read_unaligned() as f32,
            (_, 1) => (*p as f32 - 128.) / 128.,
            (_, 2) => p.cast::<i16>().read_unaligned() as f32 / 32768.,
            (_, 3) => {
                let n = ((*p as i32) | ((*p.add(1) as i32) << 8) | ((*p.add(2) as i32) << 16)) << 8
                    >> 8;
                n as f32 / 8388608.
            }
            (_, 4) => p.cast::<i32>().read_unaligned() as f32 / 2147483648.,
            _ => 0.,
        };
        crate::mixer::clean(value)
    }
    pub unsafe fn write(&self, data: *mut u8, sample: usize, value: f32) {
        let value = crate::mixer::clean(value).clamp(-1., 1.);
        let p = data.add(sample * self.bytes);
        match (self.floating, self.bytes) {
            (true, 4) => p.cast::<f32>().write_unaligned(value),
            (true, 8) => p.cast::<f64>().write_unaligned(value as f64),
            (_, 1) => *p = (value * 128. + 128.).clamp(0., 255.) as u8,
            (_, 2) => p
                .cast::<i16>()
                .write_unaligned((value as f64 * 32768.).clamp(-32768., 32767.) as i16),
            (_, 3) => {
                let n = (value as f64 * 8388608.).clamp(-8388608., 8388607.) as i32;
                for i in 0..3 {
                    *p.add(i) = (n >> (i * 8)) as u8;
                }
            }
            (_, 4) => p.cast::<i32>().write_unaligned(
                (value as f64 * 2147483648.).clamp(-2147483648., 2147483647.) as i32,
            ),
            _ => (),
        }
    }
}
impl Drop for WaveFormat {
    fn drop(&mut self) {
        unsafe {
            CoTaskMemFree(Some(self.raw.cast()));
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn pcm_and_float_formats_round_trip_with_unaligned_buffers() {
        for (floating, bytes) in [
            (false, 1),
            (false, 2),
            (false, 3),
            (false, 4),
            (true, 4),
            (true, 8),
        ] {
            let format = WaveFormat {
                raw: std::ptr::null_mut(),
                channels: 2,
                rate: 48_000,
                bytes,
                floating,
            };
            let mut storage = [0xabu8; 80];
            let values = [-1., -0.5, 0., 0.5, 1., f32::NAN, f32::INFINITY];
            unsafe {
                let data = storage.as_mut_ptr().add(1);
                for (i, value) in values.into_iter().enumerate() {
                    format.write(data, i, value);
                }
                for (i, value) in values.into_iter().enumerate() {
                    let expected = crate::mixer::clean(value);
                    assert!((format.read(data, i) - expected).abs() <= 1. / 127.);
                }
            }
            assert_eq!(storage[0], 0xab);
            assert_eq!(storage[1 + values.len() * bytes], 0xab);
        }
    }
    #[test]
    fn integer_encoding_clips_instead_of_wrapping_at_full_scale() {
        for bytes in 1..=4 {
            let format = WaveFormat {
                raw: std::ptr::null_mut(),
                channels: 1,
                rate: 44_100,
                bytes,
                floating: false,
            };
            let mut data = [0u8; 8];
            unsafe {
                format.write(data.as_mut_ptr(), 0, 2.);
                format.write(data.as_mut_ptr(), 1, -2.);
                assert!(format.read(data.as_ptr(), 0) > 0.99);
                assert_eq!(format.read(data.as_ptr(), 1), -1.);
            }
        }
    }
}

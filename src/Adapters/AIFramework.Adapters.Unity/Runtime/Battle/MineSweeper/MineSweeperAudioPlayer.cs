#nullable enable
using AIFramework.Contracts.Services;
using UnityEngine;

namespace AIFramework.Adapters.Unity.Battle
{
    /// <summary>
    /// 扫雷玩法音效桥接器：保留原版 <c>MineSweeperGame.prefab</c> 的 29 份序列化音效引用，
    /// 正常运行时通过 <see cref="BindAudioService"/> 注册到全局 <see cref="UnityAudioService"/>（<see cref="IAudioService"/>），
    /// 复用常驻音源池与全局静音状态；未绑定宿主（如独立 test 模式）时退回本地 <see cref="AudioSource"/>。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MineSweeperAudioPlayer : MonoBehaviour
    {
        private const int BaseClipId = 90000;
        private const int ClipIdBgm = BaseClipId + 0;
        private const int ClipIdClickPick = BaseClipId + 1;
        private const int ClipIdClickCheck = BaseClipId + 2;
        private const int ClipIdClickChange = BaseClipId + 3;
        private const int ClipIdSignFlag = BaseClipId + 4;
        private const int ClipIdMineHit = BaseClipId + 5;
        private const int ClipIdOpenScore1 = BaseClipId + 6;
        private const int ClipIdOpenScore2 = BaseClipId + 7;
        private const int ClipIdOpenScore3 = BaseClipId + 8;
        private const int ClipIdOpenScore4 = BaseClipId + 9;
        private const int ClipIdPropClick = BaseClipId + 10;
        private const int ClipIdPropGet = BaseClipId + 11;
        private const int ClipIdPropScan = BaseClipId + 12;
        private const int ClipIdPropDetect = BaseClipId + 13;
        private const int ClipIdVoiceGood = BaseClipId + 14;
        private const int ClipIdVoiceGreat = BaseClipId + 15;
        private const int ClipIdVoiceAwesome = BaseClipId + 16;
        private const int ClipIdVoiceExcellent = BaseClipId + 17;
        private const int ClipIdTimeHint = BaseClipId + 18;
        private const int ClipIdCountdownTick = BaseClipId + 19;
        private const int ClipIdCountdownSecond = BaseClipId + 20;
        private const int ClipIdTimeOut = BaseClipId + 21;
        private const int ClipIdAllClear = BaseClipId + 22;
        private const int ClipIdWinScore1 = BaseClipId + 23;
        private const int ClipIdWinScore2 = BaseClipId + 24;
        private const int ClipIdWinScore3 = BaseClipId + 25;
        private const int ClipIdWinScore4 = BaseClipId + 26;
        private const int ClipIdWinScroll = BaseClipId + 27;
        private const int ClipIdWinScrollEnd = BaseClipId + 28;
        private const int ClipCount = 29;

        [SerializeField] private AudioClip bgmClip = null!;
        [SerializeField] private AudioClip clickPickClip = null!;
        [SerializeField] private AudioClip clickCheckClip = null!;
        [SerializeField] private AudioClip clickChangeClip = null!;
        [SerializeField] private AudioClip signFlagClip = null!;
        [SerializeField] private AudioClip mineHitClip = null!;

        [SerializeField] private AudioClip openScore1Clip = null!;
        [SerializeField] private AudioClip openScore2Clip = null!;
        [SerializeField] private AudioClip openScore3Clip = null!;
        [SerializeField] private AudioClip openScore4Clip = null!;

        [SerializeField] private AudioClip propClickClip = null!;
        [SerializeField] private AudioClip propGetClip = null!;
        [SerializeField] private AudioClip propScanClip = null!;
        [SerializeField] private AudioClip propDetectClip = null!;

        [SerializeField] private AudioClip voiceGoodClip = null!;
        [SerializeField] private AudioClip voiceGreatClip = null!;
        [SerializeField] private AudioClip voiceAwesomeClip = null!;
        [SerializeField] private AudioClip voiceExcellentClip = null!;

        [SerializeField] private AudioClip timeHintClip = null!;
        [SerializeField] private AudioClip countdownTickClip = null!;
        [SerializeField] private AudioClip countdownSecondClip = null!;
        [SerializeField] private AudioClip timeOutClip = null!;
        [SerializeField] private AudioClip allClearClip = null!;

        [SerializeField] private AudioClip winScore1Clip = null!;
        [SerializeField] private AudioClip winScore2Clip = null!;
        [SerializeField] private AudioClip winScore3Clip = null!;
        [SerializeField] private AudioClip winScore4Clip = null!;
        [SerializeField] private AudioClip winScrollClip = null!;
        [SerializeField] private AudioClip winScrollEndClip = null!;

        private UnityAudioService? _audioService;
        private AudioSource? _bgmSource;
        private AudioSource? _sfxSource;
        private bool _isMuted;

        /// <summary>当前是否处于静音状态。</summary>
        public bool IsMuted
        {
            get
            {
                UnityAudioService? service = _audioService;
                return service != null ? service.IsMuted(AudioChannel.Master) : _isMuted;
            }
        }

        /// <summary>将本场景预制体携带的 29 份剪辑注册到框架全局音频服务。</summary>
        public void BindAudioService(UnityAudioService? audioService)
        {
            if (ReferenceEquals(_audioService, audioService))
            {
                return;
            }

            UnbindAudioService();
            _audioService = audioService;
            if (audioService == null)
            {
                return;
            }

            RegisterIfPresent(audioService, ClipIdBgm, bgmClip);
            RegisterIfPresent(audioService, ClipIdClickPick, clickPickClip);
            RegisterIfPresent(audioService, ClipIdClickCheck, clickCheckClip);
            RegisterIfPresent(audioService, ClipIdClickChange, clickChangeClip);
            RegisterIfPresent(audioService, ClipIdSignFlag, signFlagClip);
            RegisterIfPresent(audioService, ClipIdMineHit, mineHitClip);
            RegisterIfPresent(audioService, ClipIdOpenScore1, openScore1Clip);
            RegisterIfPresent(audioService, ClipIdOpenScore2, openScore2Clip);
            RegisterIfPresent(audioService, ClipIdOpenScore3, openScore3Clip);
            RegisterIfPresent(audioService, ClipIdOpenScore4, openScore4Clip);
            RegisterIfPresent(audioService, ClipIdPropClick, propClickClip);
            RegisterIfPresent(audioService, ClipIdPropGet, propGetClip);
            RegisterIfPresent(audioService, ClipIdPropScan, propScanClip);
            RegisterIfPresent(audioService, ClipIdPropDetect, propDetectClip);
            RegisterIfPresent(audioService, ClipIdVoiceGood, voiceGoodClip);
            RegisterIfPresent(audioService, ClipIdVoiceGreat, voiceGreatClip);
            RegisterIfPresent(audioService, ClipIdVoiceAwesome, voiceAwesomeClip);
            RegisterIfPresent(audioService, ClipIdVoiceExcellent, voiceExcellentClip);
            RegisterIfPresent(audioService, ClipIdTimeHint, timeHintClip);
            RegisterIfPresent(audioService, ClipIdCountdownTick, countdownTickClip);
            RegisterIfPresent(audioService, ClipIdCountdownSecond, countdownSecondClip);
            RegisterIfPresent(audioService, ClipIdTimeOut, timeOutClip);
            RegisterIfPresent(audioService, ClipIdAllClear, allClearClip);
            RegisterIfPresent(audioService, ClipIdWinScore1, winScore1Clip);
            RegisterIfPresent(audioService, ClipIdWinScore2, winScore2Clip);
            RegisterIfPresent(audioService, ClipIdWinScore3, winScore3Clip);
            RegisterIfPresent(audioService, ClipIdWinScore4, winScore4Clip);
            RegisterIfPresent(audioService, ClipIdWinScroll, winScrollClip);
            RegisterIfPresent(audioService, ClipIdWinScrollEnd, winScrollEndClip);
        }

        /// <summary>离开场景时停止扫雷 BGM 并反注册本场景剪辑，避免常驻宿主残留场景资源引用。</summary>
        public void UnbindAudioService()
        {
            UnityAudioService? service = _audioService;
            _audioService = null;
            if (service == null)
            {
                return;
            }

            if (service.CurrentBgmId == ClipIdBgm)
            {
                service.StopBgm();
            }

            for (int i = 0; i < ClipCount; i++)
            {
                service.UnregisterClip(BaseClipId + i);
            }
        }

        private void OnDestroy()
        {
            UnbindAudioService();
        }

        /// <summary>开始循环播放扫雷 BGM。</summary>
        public void PlayBgm()
        {
            UnityAudioService? service = _audioService;
            if (service != null)
            {
                if (bgmClip != null)
                {
                    service.SetVolume(AudioChannel.Bgm, 0.45f);
                    service.PlayBgm(ClipIdBgm);
                }

                return;
            }

            EnsureSources();
            if (_bgmSource == null || bgmClip == null)
            {
                return;
            }

            _bgmSource.clip = bgmClip;
            _bgmSource.loop = true;
            _bgmSource.volume = 0.45f;
            _bgmSource.mute = _isMuted;
            if (!_bgmSource.isPlaying)
            {
                _bgmSource.Play();
            }
        }

        /// <summary>停止 BGM。</summary>
        public void StopBgm()
        {
            UnityAudioService? service = _audioService;
            if (service != null)
            {
                service.StopBgm();
                return;
            }

            if (_bgmSource != null)
            {
                _bgmSource.Stop();
            }
        }

        /// <summary>切换静音并返回切换后的静音状态。</summary>
        public bool ToggleMute()
        {
            UnityAudioService? service = _audioService;
            if (service != null)
            {
                bool next = !service.IsMuted(AudioChannel.Master);
                service.SetMuted(AudioChannel.Master, next);
                _isMuted = next;
                return next;
            }

            _isMuted = !_isMuted;
            if (_bgmSource != null)
            {
                _bgmSource.mute = _isMuted;
            }

            if (_sfxSource != null)
            {
                _sfxSource.mute = _isMuted;
            }

            return _isMuted;
        }

        /// <summary>按单次翻开格数播放对应挖格/连开音效。</summary>
        public void PlayOpenScore(int newlyRevealed)
        {
            if (newlyRevealed < 5)
            {
                PlaySfx(ClipIdClickPick, clickPickClip);
            }
            else if (newlyRevealed < 10)
            {
                PlaySfx(ClipIdOpenScore1, openScore1Clip);
            }
            else if (newlyRevealed < 15)
            {
                PlaySfx(ClipIdOpenScore2, openScore2Clip);
            }
            else if (newlyRevealed < 20)
            {
                PlaySfx(ClipIdOpenScore3, openScore3Clip);
            }
            else
            {
                PlaySfx(ClipIdOpenScore4, openScore4Clip);
            }
        }

        public void PlayFlag() { PlaySfx(ClipIdSignFlag, signFlagClip); }
        public void PlayClickCheck() { PlaySfx(ClipIdClickCheck, clickCheckClip); }
        public void PlayModeChange() { PlaySfx(ClipIdClickChange, clickChangeClip); }
        public void PlayMineHit() { PlaySfx(ClipIdMineHit, mineHitClip); }
        public void PlayPropClick() { PlaySfx(ClipIdPropClick, propClickClip); }
        public void PlayPropGet() { PlaySfx(ClipIdPropGet, propGetClip); }
        public void PlayPropScan() { PlaySfx(ClipIdPropScan, propScanClip); }
        public void PlayPropDetect() { PlaySfx(ClipIdPropDetect, propDetectClip); }
        public void PlayTimeHint() { PlaySfx(ClipIdTimeHint, timeHintClip); }

        public void PlayCountdownTick()
        {
            if (countdownTickClip != null)
            {
                PlaySfx(ClipIdCountdownTick, countdownTickClip);
            }
            else
            {
                PlaySfx(ClipIdCountdownSecond, countdownSecondClip);
            }
        }

        public void PlayCountdownSecond() { PlaySfx(ClipIdCountdownSecond, countdownSecondClip); }
        public void PlayTimeOut() { PlaySfx(ClipIdTimeOut, timeOutClip); }
        public void PlayAllClear() { PlaySfx(ClipIdAllClear, allClearClip); }
        public void PlayWinScroll() { PlaySfx(ClipIdWinScroll, winScrollClip); }
        public void PlayWinScrollEnd() { PlaySfx(ClipIdWinScrollEnd, winScrollEndClip); }

        /// <summary>播放评级语音（0=Good, 1=Great, 2=Awesome, 3=Excellent）。</summary>
        public void PlayRatingVoice(int index)
        {
            switch (index)
            {
                case 0:
                    PlayVoice(ClipIdVoiceGood, voiceGoodClip);
                    break;
                case 1:
                    PlayVoice(ClipIdVoiceGreat, voiceGreatClip);
                    break;
                case 2:
                    PlayVoice(ClipIdVoiceAwesome, voiceAwesomeClip);
                    break;
                default:
                    PlayVoice(ClipIdVoiceExcellent, voiceExcellentClip);
                    break;
            }
        }

        /// <summary>播放结算逐项加分音效（stepIndex = 1..4）。</summary>
        public void PlayWinScore(int stepIndex)
        {
            switch (stepIndex)
            {
                case 1:
                    PlaySfx(ClipIdWinScore1, winScore1Clip);
                    break;
                case 2:
                    PlaySfx(ClipIdWinScore2, winScore2Clip);
                    break;
                case 3:
                    PlaySfx(ClipIdWinScore3, winScore3Clip);
                    break;
                default:
                    PlaySfx(ClipIdWinScore4, winScore4Clip);
                    break;
            }
        }

        private static void RegisterIfPresent(UnityAudioService service, int clipId, AudioClip? clip)
        {
            if (clip != null)
            {
                service.RegisterClip(clipId, clip);
            }
        }

        private void PlaySfx(int clipId, AudioClip? clip)
        {
            if (clip == null)
            {
                return;
            }

            UnityAudioService? service = _audioService;
            if (service != null)
            {
                service.PlaySfx(clipId);
                return;
            }

            PlayOneShotFallback(clip);
        }

        private void PlayVoice(int clipId, AudioClip? clip)
        {
            if (clip == null)
            {
                return;
            }

            UnityAudioService? service = _audioService;
            if (service != null)
            {
                service.PlayVoice(clipId);
                return;
            }

            PlayOneShotFallback(clip);
        }

        private void EnsureSources()
        {
            if (_bgmSource == null)
            {
                _bgmSource = gameObject.AddComponent<AudioSource>();
                _bgmSource.playOnAwake = false;
                _bgmSource.loop = true;
                _bgmSource.spatialBlend = 0f;
            }

            if (_sfxSource == null)
            {
                _sfxSource = gameObject.AddComponent<AudioSource>();
                _sfxSource.playOnAwake = false;
                _sfxSource.loop = false;
                _sfxSource.spatialBlend = 0f;
            }
        }

        private void PlayOneShotFallback(AudioClip clip)
        {
            if (_isMuted)
            {
                return;
            }

            EnsureSources();
            if (_sfxSource != null)
            {
                _sfxSource.PlayOneShot(clip);
            }
        }
    }
}

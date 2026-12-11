import { describe, expect, it } from 'vitest';
import { ApiError } from '../../api/errors';
import { describeComposerError } from './describeSendError';

describe('describeComposerError', () => {
  it('INV12_a_413_with_no_body_is_still_the_file_too_large_message', () => {
    // The proxy (nginx, client_max_body_size) rejects an oversize upload before the API can attach a ProblemDetails body.
    const result = describeComposerError(new ApiError(413));

    expect(result.message).toBe('The file is too large to upload.');
    expect(result.followUp).toBe('none');
  });

  it('a_404_with_no_code_means_the_chat_is_no_longer_writable_and_access_is_rechecked', () => {
    const result = describeComposerError(new ApiError(404));

    expect(result.followUp).toBe('checkAccess');
  });

  it('an_unexpected_status_falls_back_to_the_generic_message', () => {
    const result = describeComposerError(new ApiError(502));

    expect(result.message.length).toBeGreaterThan(0);
    expect(result.followUp).toBe('none');
  });
});

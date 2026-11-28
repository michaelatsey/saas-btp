namespace SaasBtp.Identity.Domain.Contacts;

/// <summary>What a contact is (contract.md §2): a phone number or an e-mail address.</summary>
public enum ContactKind
{
    /// <summary>A mobile phone number of the destination list, recorded in E.164.</summary>
    Phone = 1,

    /// <summary>An e-mail address, recorded as entered.</summary>
    Email = 2,
}
